/**
 * 在**关闭栅格壳**上开窗，并用环带替换那块区域。
 *
 * 为什么需要它
 * ------------
 * `topology.ts` 的环带能造「一张带孔的皮」，但它是一张孤立的皮。脸需要的是
 * 「头上有个洞，洞口就是眼眶」——洞必须开在已有的头壳上，且**边界顶点就是头壳
 * 原有的顶点**。只有这样才不会出现「补片边缘那条线」。
 *
 * 栅格壳的结构（sweep 的输出）正好适合开窗：顶点是 `i × stride + j` 的整数下标，
 * 一个站 × 一个环向列 = 一个 quad。所以「开窗」在拓扑上是一件纯粹的事：
 *
 *   1. 选定下标矩形 [i0..i1] × [j0..j1]，删掉矩形**内部**的 quad；
 *   2. 矩形四条边上的顶点全部保留 —— 它们自动成为洞口的边界环；
 *   3. 用这个边界环当外环，桥接到内环（眼裂），中间层沿法线凹陷。
 *
 * 因为第 2 步复用的是原顶点索引，洞口与壳之间**不可能**有缝：这条是索引性质，
 * 不是精度性质。这正是前面十几版靠「贴片 + 藏边」做不到的事。
 *
 * 参数空间的约定（与 sweep 的 surface 一致）：
 * - `t` ∈ [0,1] 沿母线弧长归一化；
 * - `φ` 单位为度，0 = 第一半径轴。
 * 所有几何都从**双线性插值**取，而不是 `surface.sample`——后者在 t 方向按最近站
 * 取整，用它做内环会把环切成阶梯。
 */

import * as THREE from "three";

/** 规则栅格壳：顶点顺序为 `i * (sides + 1) + j`。 */
export interface ShellGrid {
  readonly geometry: THREE.BufferGeometry;
  readonly sides: number;
  readonly stations: number;
  /** 各站的弧长归一化参数，单调递增，长度 = stations。 */
  readonly stationT: readonly number[];
}

export interface ShellWindowSpec {
  /**
   * 窗口在**参数域**的站范围 `[t0, t1]`，t ∈ [0,1] 沿母线弧长归一化。
   *
   * 用参数而不是站下标：站数由 profile 采样与 refine 共同决定，配方里写死下标
   * 一旦采样数变化就会错位（实测过一次：同一份 profile 在展开前后站数从 38 变成 112）。
   */
  readonly tRange: readonly [number, number];
  /** 窗口的环向范围 `[φ0, φ1]`（度）。不能跨 0°，也不能与另一个窗口重叠。 */
  readonly phiRange: readonly [number, number];
  /** 孔在参数域的半跨度：`[Δt, Δφ(度)]`。 */
  readonly innerHalf: readonly [number, number];
  /** 孔形状。`almond` 下半弧压到 0.72 倍，两端成尖角（眼角）。 */
  readonly shape?: "ellipse" | "almond";
  /** 桥接层数（≥1）。 */
  readonly rings?: number;
  /** 沿曲面法线的深度剖面（米），u=0 在外框、u=1 在内环。负值向内凹。 */
  readonly depth?: (u: number) => number;
}

export interface ShellWindowResult {
  readonly geometry: THREE.BufferGeometry;
  /** 洞口边界环（原壳顶点索引）。 */
  readonly outerLoop: readonly number[];
  /** 内环（新顶点索引）。 */
  readonly innerLoop: readonly number[];
  readonly removedQuads: number;
  readonly stats: {
    readonly triangleCount: number;
    readonly boundaryEdges: number;
    readonly nonManifoldEdges: number;
  };
}

/** 汇总后的开窗记录（环索引已随紧凑化重映射）。 */
interface ShellOpeningRecord {
  readonly outer: number[];
  readonly inner: number[];
  readonly removedQuads: number;
  readonly stats: ShellWindowResult["stats"];
}

const DEG = Math.PI / 180;

/** 站参数 → 连续站坐标（用于双线性插值）。 */
function stationCoord(stationT: readonly number[], t: number): { i0: number; i1: number; f: number } {
  const n = stationT.length;
  const clamped = Math.min(1, Math.max(0, t));
  if (n < 2) return { i0: 0, i1: 0, f: 0 };
  let i0 = 0;
  while (i0 < n - 2 && stationT[i0 + 1]! <= clamped) i0++;
  const a = stationT[i0]!;
  const b = stationT[i0 + 1]!;
  const f = b > a ? (clamped - a) / (b - a) : 0;
  return { i0, i1: Math.min(n - 1, i0 + 1), f };
}

/** 双线性取点：在栅格面上按 (t, φ) 连续求值。 */
function gridPoint(
  positions: ArrayLike<number>,
  sides: number,
  stationT: readonly number[],
  t: number,
  phiDeg: number,
  out: THREE.Vector3,
): THREE.Vector3 {
  const stride = sides + 1;
  const { i0, i1, f } = stationCoord(stationT, t);
  // φ 归一到 [0, 360)，再落到 [0, sides) 的连续列坐标。
  let phi = phiDeg % 360;
  if (phi < 0) phi += 360;
  const jc = (phi / 360) * sides;
  const j0 = Math.floor(jc) % sides;
  const j1 = (j0 + 1) % sides;
  const g = jc - Math.floor(jc);

  const read = (i: number, j: number): [number, number, number] => {
    const base = (i * stride + j) * 3;
    return [positions[base]!, positions[base + 1]!, positions[base + 2]!];
  };
  const lerp3 = (a: [number, number, number], b: [number, number, number], k: number): [number, number, number] => [
    a[0] + (b[0] - a[0]) * k,
    a[1] + (b[1] - a[1]) * k,
    a[2] + (b[2] - a[2]) * k,
  ];
  const rowA = lerp3(read(i0, j0), read(i0, j1), g);
  const rowB = lerp3(read(i1, j0), read(i1, j1), g);
  const p = lerp3(rowA, rowB, f);
  return out.set(p[0], p[1], p[2]);
}

/** 双线性法线（用两次差分叉积，方向朝外）。 */
function gridNormal(
  positions: ArrayLike<number>,
  sides: number,
  stationT: readonly number[],
  t: number,
  phiDeg: number,
  out: THREE.Vector3,
): THREE.Vector3 {
  const step = 1;
  const a = gridPoint(positions, sides, stationT, t, phiDeg - step, new THREE.Vector3());
  const b = gridPoint(positions, sides, stationT, t, phiDeg + step, new THREE.Vector3());
  const c = gridPoint(positions, sides, stationT, t - 0.004, phiDeg, new THREE.Vector3());
  const d = gridPoint(positions, sides, stationT, t + 0.004, phiDeg, new THREE.Vector3());
  const du = new THREE.Vector3().subVectors(b, a);
  const dv = new THREE.Vector3().subVectors(d, c);
  const n = new THREE.Vector3().crossVectors(du, dv);
  if (n.lengthSq() < 1e-20) return out.set(0, 0, 1);
  return out.copy(n.normalize());
}

/**
 * 在栅格壳上开一个窗，并桥接到内环。
 *
 * 返回的是**新几何**（原几何不被修改），索引沿用原顶点，只是重组 + 追加。
 */
export function openShellWindow(shell: ShellGrid, spec: ShellWindowSpec): ShellWindowResult {
  const { sides, stations, stationT } = shell;
  const stride = sides + 1;
  const srcPos = shell.geometry.getAttribute("position") as THREE.BufferAttribute;
  const srcIndex = shell.geometry.getIndex();
  if (!srcIndex) throw new Error("shellWindow: 壳必须带索引");
  const positions: number[] = Array.from(srcPos.array as ArrayLike<number>);
  const indices: number[] = Array.from(srcIndex.array as ArrayLike<number>);
  // uv 必须跟着顶点走：产品管线恒需 TEXCOORD_0，追加顶点也要有一份。
  const srcUv = shell.geometry.getAttribute("uv") as THREE.BufferAttribute | undefined;
  const uvs: number[] = srcUv ? Array.from(srcUv.array as ArrayLike<number>) : [];

  // 站范围换算：参数域 → 下标。站数由 profile 采样与 refine 决定，所以配方只写 t。
  const clamp01 = (v: number): number => Math.min(1, Math.max(0, v));
  let i0 = 0;
  let i1 = stations - 1;
  {
    const a = clamp01(Math.min(spec.tRange[0], spec.tRange[1]));
    const b = clamp01(Math.max(spec.tRange[0], spec.tRange[1]));
    i0 = 0;
    while (i0 < stations - 2 && stationT[i0 + 1]! <= a) i0++;
    i1 = i0 + 1;
    while (i1 < stations - 1 && stationT[i1]! < b) i1++;
  }
  // 环向范围换算：度 → 列下标。环绕由 (j0 < j1) 保证，跨 0° 的窗口不支持（会把环切断）。
  const toCol = (phiDeg: number): number => {
    let phi = phiDeg % 360;
    if (phi < 0) phi += 360;
    return Math.round((phi / 360) * sides);
  };
  const pa = toCol(Math.min(spec.phiRange[0], spec.phiRange[1]));
  const pb = toCol(Math.max(spec.phiRange[0], spec.phiRange[1]));
  let j0 = pa;
  let j1 = pb;
  if (j0 > j1) throw new Error(`shellWindow: 环向范围 [${spec.phiRange}] 跨了 0° 接缝，不支持`);
  j0 = Math.max(0, j0);
  j1 = Math.min(sides - 1, j1);

  if (!(0 <= i0 && i0 < i1 && i1 <= stations - 1)) {
    throw new Error(`shellWindow: 站范围 [${spec.tRange}] 换算后为 [${i0},${i1}]，无效（stations=${stations}）`);
  }
  if (!(0 <= j0 && j0 < j1 && j1 <= sides - 1)) {
    throw new Error(`shellWindow: 环向范围 [${spec.phiRange}] 换算后为 [${j0},${j1}]，无效（sides=${sides}）`);
  }

  // ── 1. 删掉窗口内部的 quad ──
  //
  // 判定按**顶点索引**，不按数组位置：这样与 indices 的排列顺序无关，
  // 因此可以连续开多个窗（第二次开窗时 indices 已经不是原始布局）。
  // 索引必须 < stations·stride：桥接追加的新顶点与封口顶点都超出这个范围，
  // 对它们取 floor(v/stride)、v%stride 没有意义，会算出假的 (i,j) 而误删别的窗的桥接。
  //
  // 形状用**参数域椭圆**而不是矩形。矩形删法的边界是四条直边 + 四个 90° 角，
  // 把顶点拉到圆上的位移接近半个窗口，周围 quad 会被拉出一圈「衣领」高台。
  // 椭圆删法的边界是阶梯圆，把阶梯顶点拉到真圆上的位移 < 一个栅格，
  // 过渡自然，且洞口外形就是椭圆（眼角成尖角）。
  const gridVertMax = stations * stride;
  const tc = (stationT[i0]! + stationT[i1]!) / 2;
  const phic = ((j0 + j1) / 2 / sides) * 360;
  const dtHalf = Math.max(1e-6, (stationT[i1]! - stationT[i0]!) / 2);
  const dpHalf = Math.max(1e-6, ((j1 - j0) / 2 / sides) * 360);

  /** 栅格点 (i, j) 是否落在参数域椭圆内。 */
  const inWindowIJ = (i: number, j: number): boolean => {
    const x = (stationT[i]! - tc) / dtHalf;
    const y = ((j / sides) * 360 - phic) / dpHalf;
    return x * x + y * y <= 1;
  };

  // 先确定**哪些 quad 要删**（四角全在椭圆内），再据此删三角形。
  // 不能拿「三角形三个顶点都在椭圆内」当判据：一个 quad 可能三个角在内、一个在外，
  // 那样会只删掉半个 quad，留下一条对角裂缝（实测开放边从 362 涨到 377 就是这个）。
  const deletedQuad = new Set<string>();
  for (let i = i0; i < i1; i++) {
    for (let j = j0; j < j1; j++) {
      if (
        inWindowIJ(i, j) &&
        inWindowIJ(i, j + 1) &&
        inWindowIJ(i + 1, j + 1) &&
        inWindowIJ(i + 1, j)
      ) {
        deletedQuad.add(`${i}_${j}`);
      }
    }
  }
  const removedQuads = deletedQuad.size;

  /** 三角形 → 它所属 quad 的 (i, j)（顶点必须正好是同一个 2×2 block 的三个角）。 */
  const quadOfTriangle = (a: number, b: number, c: number): [number, number] | null => {
    if (a >= gridVertMax || b >= gridVertMax || c >= gridVertMax) return null;
    const ia = Math.floor(a / stride);
    const ja = a % stride;
    const ib = Math.floor(b / stride);
    const jb = b % stride;
    const ic = Math.floor(c / stride);
    const jc = c % stride;
    const iMin = Math.min(ia, ib, ic);
    const iMax = Math.max(ia, ib, ic);
    const jMin = Math.min(ja, jb, jc);
    const jMax = Math.max(ja, jb, jc);
    if (iMax - iMin !== 1 || jMax - jMin !== 1) return null;
    return [iMin, jMin];
  };

  const kept: number[] = [];
  let removedTris = 0;
  for (let k = 0; k < indices.length; k += 3) {
    const a = indices[k]!;
    const b = indices[k + 1]!;
    const c = indices[k + 2]!;
    const quad = quadOfTriangle(a, b, c);
    if (quad && deletedQuad.has(`${quad[0]}_${quad[1]}`)) {
      removedTris += 1;
      continue;
    }
    kept.push(a, b, c);
  }

  // ── 2. 洞口边界环：从被删 quad 的有向边里筛出只出现一次的那些 ──
  //
  // 相邻 quad 的共享边方向相反，会互相抵消；剩下的单向边连起来就是一圈环，
  // 且方向一致（不需要事后排序，也就不会在 atan2 的 ±180 处把环切断）。
  const directed = new Map<string, [number, number]>();
  const vertexIndex = (i: number, j: number): number => i * stride + j;
  for (let i = i0; i < i1; i++) {
    for (let j = j0; j < j1; j++) {
      if (
        !(
          inWindowIJ(i, j) &&
          inWindowIJ(i, j + 1) &&
          inWindowIJ(i + 1, j + 1) &&
          inWindowIJ(i + 1, j)
        )
      ) {
        continue;
      }
      const p00 = vertexIndex(i, j);
      const p01 = vertexIndex(i, j + 1);
      const p11 = vertexIndex(i + 1, j + 1);
      const p10 = vertexIndex(i + 1, j);
      const ring: [number, number][] = [
        [p00, p01],
        [p01, p11],
        [p11, p10],
        [p10, p00],
      ];
      for (const [a, b] of ring) {
        const reverse = `${b}>${a}`;
        if (directed.has(reverse)) {
          directed.delete(reverse);
        } else {
          directed.set(`${a}>${b}`, [a, b]);
        }
      }
    }
  }
  if (directed.size === 0) {
    throw new Error(
      `shellWindow: 参数域椭圆内不含任何完整 quad（tRange=${JSON.stringify(spec.tRange)}，phiRange=${JSON.stringify(spec.phiRange)}；` +
        `stations=${stations} sides=${sides} i0..i1=${i0}..${i1} j0..j1=${j0}..${j1} tc=${tc.toFixed(4)} dtHalf=${dtHalf.toFixed(5)} ` +
        `phic=${phic.toFixed(2)} dpHalf=${dpHalf.toFixed(2)}；扫过的 quad 数 ${i1 - i0}×${j1 - j0}）`,
    );
  }

  const nextOf = new Map<number, number>();
  for (const [a, b] of directed.values()) {
    if (nextOf.has(a)) {
      throw new Error("shellWindow: 洞口边界在某个顶点分叉，说明窗口形状非凸（椭圆判定不该出现）");
    }
    nextOf.set(a, b);
  }
  const outerLoop: number[] = [];
  {
    const start = directed.values().next().value![0];
    let cur = start;
    for (let guard = 0; guard <= directed.size; guard++) {
      outerLoop.push(cur);
      const nxt = nextOf.get(cur);
      if (nxt === undefined) throw new Error("shellWindow: 洞口边界断链（报告为 open boundary 即此处不闭环）");
      if (nxt === start) break;
      cur = nxt;
      if (guard === directed.size) throw new Error("shellWindow: 洞口边界未闭环");
    }
    if (outerLoop.length !== directed.size) {
      throw new Error(`shellWindow: 洞口边界长度 ${outerLoop.length} 与边界边数 ${directed.size} 不一致`);
    }
    if (outerLoop.length % 2 !== 0) {
      throw new Error("shellWindow: 洞口边界点数为奇数，桥接需要偶数点");
    }
  }

  // ── 3. 外框推到真椭圆 + 内环 + 中间层 ──
  //
  // 外框顶点现在落在阶梯圆周上，|(x,y)| ≈ 1 但不精确。直接按半径归一化推到
  // 单位圆（位移 < 一个栅格），再乘各自半径得到内外两环的参数位置。
  // 用方形→圆映射 u = x·√(1−y²/2) 在这里是错的：它把 |(x,y)|<1 的点推向中心，
  // 阶梯点会被整体缩成一个小圆。
  const count = outerLoop.length;
  const rings = Math.max(1, Math.min(Math.round(spec.rings ?? 3), 32));
  const shape = spec.shape ?? "ellipse";
  const [dtInner, dpInner] = spec.innerHalf;
  const depth = spec.depth ?? (() => 0);

  const unit: { x: number; y: number }[] = outerLoop.map((vertex) => {
    const pt = gridTAt(positions, sides, stationT, vertex);
    const pp = gridPhiAt(sides, vertex);
    const x = (pt - tc) / dtHalf;
    const y = (pp - phic) / dpHalf;
    const r = Math.sqrt(x * x + y * y);
    return r > 1e-9 ? { x: x / r, y: y / r } : { x: 1, y: 0 };
  });

  const point = new THREE.Vector3();
  const normal = new THREE.Vector3();

  // 外框顶点**不动**：它必须留在栅格上，否则与洞外那圈 quad 之间会拉开一扇
  // 扇形三角（实测在脸上是一圈发亮凸台，像贴了个眼罩）。
  // 外框形状因此是阶梯圆——阶梯的台阶宽度就是一个栅格，200 边下 1.8°，
  // 在 1.62 m 的角色头上不到 2.5 mm，肉眼不可见。
  // 想彻底消掉台阶，得把洞外一圈 quad 也重建成同心环（局部重拓扑），
  // 那是下一步的事，不是这里推顶点能解决的。

  const layerVerts: number[][] = [];
  for (let k = 0; k < rings; k++) {
    const s = (k + 1) / rings;
    // 半径**同时**从窗口椭圆插值到内环椭圆，深度独立插值。
    // 只插深度、半径全取内环的话，整个窗口就是一根等半径的圆柱加一圈大三角过渡，
    // 渲染出来是脸上一块凸台底下开个深洞——这是眼窝看起来像「眼罩」的真正原因。
    const rT = dtHalf + (dtInner - dtHalf) * s;
    const rP = dpHalf + (dpInner - dpHalf) * s;
    const shift = depth(s);
    const verts: number[] = [];
    for (let n = 0; n < count; n++) {
      const { x, y } = unit[n]!;
      // almond：下半弧压到 0.72 倍，两端（y≈0）不受影响，尖角保留。
      const yy = shape === "almond" && y < 0 ? y * 0.72 : y;
      const t = tc + rT * x;
      const phi = phic + rP * yy;
      // 位置走参数域取值（落在壳面上），只有 depth 是法向偏移。
      // 用直线 lerp 会让中间层切进壳里，小窗口看不出来，大窗口就成了塌陷的坑。
      gridPoint(positions, sides, stationT, t, phi, point);
      gridNormal(positions, sides, stationT, t, phi, normal);
      const index = positions.length / 3;
      positions.push(
        point.x + normal.x * shift,
        point.y + normal.y * shift,
        point.z + normal.z * shift,
      );
      // uv 沿用壳的参数化口径：u = φ/360，v = t。
      uvs.push(phi / 360, t);
      verts.push(index);
    }
    layerVerts.push(verts);
  }
  const innerLoop = layerVerts[rings - 1]!;

  // ── 4. 桥接三角形 ──
  const added: number[] = [];
  for (let k = 0; k < rings; k++) {
    const A = k === 0 ? outerLoop : layerVerts[k - 1]!;
    const B = layerVerts[k]!;
    for (let n = 0; n < count; n++) {
      const n2 = (n + 1) % count;
      added.push(A[n]!, B[n]!, A[n2]!);
      added.push(A[n2]!, B[n]!, B[n2]!);
    }
  }

  // 绕向：用第一个三角形的法线与曲面法线比对，不一致就整体翻转。
  {
    const a = new THREE.Vector3().fromArray(positions, added[0]! * 3);
    const b = new THREE.Vector3().fromArray(positions, added[1]! * 3);
    const c = new THREE.Vector3().fromArray(positions, added[2]! * 3);
    const faceNormal = new THREE.Vector3().crossVectors(
      new THREE.Vector3().subVectors(b, a),
      new THREE.Vector3().subVectors(c, a),
    );
    const u0 = unit[0]!;
    gridNormal(positions, sides, stationT, tc + dtInner * u0.x, phic + dpInner * u0.y, normal);
    if (faceNormal.dot(normal) < 0) {
      for (let k = 0; k < added.length; k += 3) {
        const tmp = added[k + 1]!;
        added[k + 1] = added[k + 2]!;
        added[k + 2] = tmp;
      }
    }
  }

  const finalIndices = kept.concat(added);
  const geometry = new THREE.BufferGeometry();
  geometry.setAttribute("position", new THREE.Float32BufferAttribute(positions, 3));
  if (uvs.length === positions.length / 3 * 2) {
    geometry.setAttribute("uv", new THREE.Float32BufferAttribute(uvs, 2));
  }
  geometry.setIndex(finalIndices);
  geometry.computeVertexNormals();

  // 边统计（与 topology.ts 同口径）。
  const edgeCount = new Map<string, number>();
  for (let k = 0; k < finalIndices.length; k += 3) {
    const tri = [finalIndices[k]!, finalIndices[k + 1]!, finalIndices[k + 2]!];
    for (let e = 0; e < 3; e++) {
      const a = tri[e]!;
      const b = tri[(e + 1) % 3]!;
      const key = a < b ? `${a}_${b}` : `${b}_${a}`;
      edgeCount.set(key, (edgeCount.get(key) ?? 0) + 1);
    }
  }
  let boundaryEdges = 0;
  let nonManifoldEdges = 0;
  for (const uses of edgeCount.values()) {
    if (uses === 1) boundaryEdges += 1;
    else if (uses > 2) nonManifoldEdges += 1;
  }

  return {
    geometry,
    outerLoop,
    innerLoop,
    removedQuads,
    stats: {
      triangleCount: finalIndices.length / 3,
      boundaryEdges,
      nonManifoldEdges,
    },
  };
}

/** 顶点索引 → 站参数 t（栅格行列反解）。 */
function gridTAt(positions: ArrayLike<number>, sides: number, stationT: readonly number[], vertex: number): number {
  const stride = sides + 1;
  const i = Math.floor(vertex / stride);
  return stationT[Math.min(stationT.length - 1, i)]!;
}

/** 顶点索引 → 环向角 φ（度）。 */
function gridPhiAt(sides: number, vertex: number): number {
  const stride = sides + 1;
  const j = vertex % stride;
  return (j / sides) * 360;
}

/**
 * 删掉未被任何三角形引用的顶点并重映射索引。
 *
 * 开窗必然把矩形内部的顶点变成孤儿（它们原本只被被删的 quad 引用）。不清理的话
 * 每开一个窗就留一批废顶点，门禁会报 `geom-isolated-vertex`，GLB 也跟着变大。
 */
function compactGeometry(
  positions: readonly number[],
  uvs: readonly number[],
  indices: readonly number[],
): { positions: number[]; uvs: number[]; indices: number[]; removed: number; remap: Int32Array } {
  const vertexCount = positions.length / 3;
  const used = new Uint8Array(vertexCount);
  for (const v of indices) used[v] = 1;
  const remap = new Int32Array(vertexCount).fill(-1);
  const outPos: number[] = [];
  const outUv: number[] = [];
  const hasUv = uvs.length === vertexCount * 2;
  for (let i = 0; i < vertexCount; i++) {
    if (!used[i]) continue;
    remap[i] = outPos.length / 3;
    outPos.push(positions[i * 3]!, positions[i * 3 + 1]!, positions[i * 3 + 2]!);
    if (hasUv) outUv.push(uvs[i * 2]!, uvs[i * 2 + 1]!);
  }
  const outIndex = indices.map((v) => remap[v]!);
  return { positions: outPos, uvs: outUv, indices: outIndex, removed: vertexCount - outPos.length / 3, remap };
}

/**
 * 连续开多个窗。
 *
 * 每个窗的栅格参数来自**原始**壳（`stations` / `sides` / `stationT` 在开窗前后不变，
 * 开窗只删三角形、追加顶点），所以串联不会错位。参数化曲面接口原样带过去——
 * 注意它在洞口范围内已经不是「面」而只是数学延拓，别拿它去贴洞里的东西。
 * 全部窗口开完后统一压缩顶点（压缩会重排索引，必须在所有窗口都按栅格下标操作之后）。
 */
export function openShellWindows(
  base: THREE.BufferGeometry,
  sides: number,
  specs: readonly ShellWindowSpec[],
): THREE.BufferGeometry {
  const surface = base.userData["surface"] as
    | { stations: number; stationT: readonly number[] }
    | undefined;
  if (!surface) throw new Error("shellWindow: 壳缺少 userData.surface，无法开窗");
  let geometry = base;
  const loops: ShellOpeningRecord[] = [];
  for (const spec of specs) {
    const result = openShellWindow(
      { geometry, sides, stations: surface.stations, stationT: surface.stationT },
      spec,
    );
    geometry = result.geometry;
    loops.push({
      outer: [...result.outerLoop],
      inner: [...result.innerLoop],
      removedQuads: result.removedQuads,
      stats: result.stats,
    });
  }

  const pos = geometry.getAttribute("position") as THREE.BufferAttribute;
  const uv = geometry.getAttribute("uv") as THREE.BufferAttribute | undefined;
  const compacted = compactGeometry(
    Array.from(pos.array as ArrayLike<number>),
    uv ? Array.from(uv.array as ArrayLike<number>) : [],
    Array.from(geometry.getIndex()!.array as ArrayLike<number>),
  );
  const out = new THREE.BufferGeometry();
  out.setAttribute("position", new THREE.Float32BufferAttribute(compacted.positions, 3));
  if (compacted.uvs.length > 0) {
    out.setAttribute("uv", new THREE.Float32BufferAttribute(compacted.uvs, 2));
  }
  out.setIndex(compacted.indices);
  out.computeVertexNormals();
  out.userData["surface"] = surface;
  // 环索引跟着重映射走，否则 `openings` 里记的是压缩前的旧下标。
  out.userData["openings"] = loops.map((entry) => ({
    ...entry,
    outer: entry.outer.map((v) => compacted.remap[v]!),
    inner: entry.inner.map((v) => compacted.remap[v]!),
  }));
  out.userData["compacted"] = { removedVertices: compacted.removed };
  return out;
}

/**
 * 配方参数 → 窗描述。JSON 里 `depth` 写成 `[起点, 峰值]` 二元组，
 * 中间按半正弦过渡（u=0/1 回到起点，u=0.5 到峰值）。
 */
export function readOpenings(params: Readonly<Record<string, unknown>>): ShellWindowSpec[] {
  const raw = params["openings"];
  if (!Array.isArray(raw) || raw.length === 0) return [];
  return raw.map((entry, index) => {
    if (typeof entry !== "object" || entry === null) {
      throw new Error(`sweep: openings[${index}] 必须是对象`);
    }
    const row = entry as Record<string, unknown>;
    const tRange = row["tRange"];
    const phiRange = row["phiRange"];
    const innerHalf = row["innerHalf"];
    if (!Array.isArray(tRange) || tRange.length !== 2) {
      throw new Error(`sweep: openings[${index}].tRange 必须是 [t0,t1]（t∈[0,1]）`);
    }
    if (!Array.isArray(phiRange) || phiRange.length !== 2) {
      throw new Error(`sweep: openings[${index}].phiRange 必须是 [φ0,φ1]（度）`);
    }
    if (!Array.isArray(innerHalf) || innerHalf.length !== 2) {
      throw new Error(`sweep: openings[${index}].innerHalf 必须是 [Δt, Δφ]`);
    }
    const [t0, t1] = tRange as number[];
    const [p0, p1] = phiRange as number[];
    const [dt, dp] = innerHalf as number[];
    if ([t0, t1, p0, p1, dt, dp].some((v) => typeof v !== "number")) {
      throw new Error(`sweep: openings[${index}] 的区间与半跨度必须是数字`);
    }
    const shape = row["shape"] === "almond" ? "almond" : "ellipse";
    const rings = typeof row["rings"] === "number" ? row["rings"] : 3;
    let depth: ((u: number) => number) | undefined;
    if (Array.isArray(row["depth"]) && row["depth"].length === 2) {
      const [start, peak] = row["depth"] as number[];
      // u=0 是洞口外缘（就在壳面上），u=1 是内环（最深处）。
      // 用半正弦 sin(πu/2)：单调升到底、末端导数为 0，所以内环那一圈不会留下折边。
      // 写成 sin(πu) 是错的——它是拱形，两端都归零，内环会被抬回壳面。
      depth = (u: number) => start! + (peak! - start!) * Math.sin((Math.PI * u) / 2);
    }
    return {
      tRange: [t0!, t1!] as const,
      phiRange: [p0!, p1!] as const,
      innerHalf: [dt!, dp!] as const,
      shape,
      rings,
      depth,
    } satisfies ShellWindowSpec;
  });
}

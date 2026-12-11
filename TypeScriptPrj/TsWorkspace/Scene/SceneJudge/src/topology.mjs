// 拓扑测量器 —— 回答「这个网格能不能用」，与它长什么样无关。
//
// 五个量，每个都能单独定位到网格：
//   degenerate    面积 ≈ 0 的三角形（导出器最常见，会让法线变成 NaN）
//   nonManifold   被 3 个及以上面共享的边（不可缝合、布尔会炸）
//   flipped       与邻面朝向相反的面（双面渲染才看不出来）
//   selfIntersect 不相邻却相交的三角形对（渲染出黑斑、法线互相穿插）
//   duplicate     同位置顶点数（不是错误，但说明焊接没做，量化后会裂）
//
// 自交是这里唯一的重活：朴素检测是 O(n²)，186k 面要 1.7e10 次。用**均匀网格哈希**
// 把三角形按包围盒塞进格子，只在同格内两两比较，复杂度降到 O(n·k)，k 是单格平均面数。
// 格子边长取 2× 平均边长：太小则相邻面被拆散（漏检），太大则 k 爆掉（退化成 O(n²)）。

const EPS_AREA = 1e-12;

function sub(a, b) {
  return [a[0] - b[0], a[1] - b[1], a[2] - b[2]];
}
function cross(a, b) {
  return [a[1] * b[2] - a[2] * b[1], a[2] * b[0] - a[0] * b[2], a[0] * b[1] - a[1] * b[0]];
}
function dot(a, b) {
  return a[0] * b[0] + a[1] * b[1] + a[2] * b[2];
}
function len(a) {
  return Math.hypot(a[0], a[1], a[2]);
}

export function triVerts(pos, i0, i1, i2) {
  return [
    [pos[i0 * 3], pos[i0 * 3 + 1], pos[i0 * 3 + 2]],
    [pos[i1 * 3], pos[i1 * 3 + 1], pos[i1 * 3 + 2]],
    [pos[i2 * 3], pos[i2 * 3 + 1], pos[i2 * 3 + 2]],
  ];
}

/**
 * 三角-三角是否相交（Möller 1997 分离轴，含共面情形）。
 * 为了速度先做 AABB 预筛，这个函数只在预筛通过后调用。
 */
export function triTriIntersect(a, b) {
  // 只承认「真正穿透」：必须有顶点严格落在平面两侧。
  // 顶点恰好落在另一三角平面上（db 含 0）属于「接触」——立方体沿棱相接、
  // 相邻面共用一条边，全都属于这一类。把它们算成自交会让任何硬边模型都报错。
  const EPS_D = 1e-9;
  const straddle = (d) => d.some((v) => v > EPS_D) && d.some((v) => v < -EPS_D);

  const e1 = sub(a[1], a[0]);
  const e2 = sub(a[2], a[0]);
  const n1 = cross(e1, e2);
  const d1 = -dot(n1, a[0]);
  const db = [dot(n1, b[0]) + d1, dot(n1, b[1]) + d1, dot(n1, b[2]) + d1];
  if (!straddle(db)) return false;

  const f1 = sub(b[1], b[0]);
  const f2 = sub(b[2], b[0]);
  const n2 = cross(f1, f2);
  const d2 = -dot(n2, b[0]);
  const da = [dot(n2, a[0]) + d2, dot(n2, a[1]) + d2, dot(n2, a[2]) + d2];
  if (!straddle(da)) return false;

  const D = cross(n1, n2);
  // 共面/平行保护：D≈0 时投影区间退化成 [0,0]，区间重叠测试恒真，
  // 会把「共面但不相交」误报成自交（自验里立方体报 8 对就是这个）。
  // 共面重叠在装配式模型里极少见，且共享顶点的相邻面已被排除，这里保守判为不相交。
  const dLen = len(D);
  const nScale = len(n1) * len(n2);
  if (dLen < 1e-12 * nScale || dLen < 1e-18) return false;

  const proj = (p) => dot(p, D);
  const pa = [proj(a[0]), proj(a[1]), proj(a[2])];
  const pb = [proj(b[0]), proj(b[1]), proj(b[2])];
  const maxA = Math.max(...pa), minA = Math.min(...pa);
  const maxB = Math.max(...pb), minB = Math.min(...pb);
  return !(minA > maxB || minB > maxA);
}

function aabbOf(t) {
  return {
    min: [Math.min(t[0][0], t[1][0], t[2][0]), Math.min(t[0][1], t[1][1], t[2][1]), Math.min(t[0][2], t[1][2], t[2][2])],
    max: [Math.max(t[0][0], t[1][0], t[2][0]), Math.max(t[0][1], t[1][1], t[2][1]), Math.max(t[0][2], t[1][2], t[2][2])],
  };
}

function aabbOverlap(a, b, pad) {
  return (
    a.min[0] - pad <= b.max[0] && b.min[0] - pad <= a.max[0] &&
    a.min[1] - pad <= b.max[1] && b.min[1] - pad <= a.max[1] &&
    a.min[2] - pad <= b.max[2] && b.min[2] - pad <= a.max[2]
  );
}

export function measureTopology(glb, opts = {}) {
  const pos = glb.positions;
  const idx = glb.indices;
  const triCount = glb.triangleCount;

  // ── 退化面 + 边长统计（决定哈希格大小）──
  let degenerate = 0;
  let edgeSum = 0;
  let edgeN = 0;
  const areas = new Float64Array(triCount);
  for (let t = 0; t < triCount; t++) {
    const [a, b, c] = triVerts(pos, idx[t * 3], idx[t * 3 + 1], idx[t * 3 + 2]);
    const area = 0.5 * len(cross(sub(b, a), sub(c, a)));
    areas[t] = area;
    if (area < EPS_AREA) degenerate++;
    edgeSum += len(sub(b, a)) + len(sub(c, b)) + len(sub(a, c));
    edgeN += 3;
  }
  const avgEdge = edgeN > 0 ? edgeSum / edgeN : 0;

  // ── 边表：非流形 + 面朝向 ──
  const edgeMap = new Map();
  const key = (a, b) => (a < b ? a * 4294967296 + b : b * 4294967296 + a);
  const flipCount = (v0, v1) => (v0 < v1 ? 1 : -1);
  for (let t = 0; t < triCount; t++) {
    const v = [idx[t * 3], idx[t * 3 + 1], idx[t * 3 + 2]];
    for (let e = 0; e < 3; e++) {
      const a = v[e], b = v[(e + 1) % 3];
      const k = key(a, b);
      const rec = edgeMap.get(k);
      if (!rec) edgeMap.set(k, { n: 1, orient: flipCount(a, b), t });
      else {
        rec.n++;
        rec.orient += flipCount(a, b);
      }
    }
  }
  let nonManifold = 0;
  let boundary = 0;
  for (const rec of edgeMap.values()) {
    if (rec.n > 2) nonManifold++;
    else if (rec.n === 1) boundary++;
  }
  // 朝向一致：每条流形内边两侧的绕序必须相反，累加后应为 0
  let flippedEdges = 0;
  for (const rec of edgeMap.values()) if (rec.n === 2 && Math.abs(rec.orient) !== 0) flippedEdges++;

  // ── 重复顶点（量化到 0.01 mm）──
  const grid = new Map();
  let duplicate = 0;
  const q = 100000; // 0.01 mm
  for (let i = 0; i < glb.vertexCount; i++) {
    const k = `${Math.round(pos[i * 3] * q)},${Math.round(pos[i * 3 + 1] * q)},${Math.round(pos[i * 3 + 2] * q)}`;
    const c = grid.get(k) ?? 0;
    if (c === 1) duplicate++;
    grid.set(k, c + 1);
  }

  // ── 三角形 → 网格归属 ──
  // 装配式模型（角色、机械）由几十上百个独立壳拼成，壳与壳互相穿插是**常态且允许**的
  // （眼球埋进脸、头发插进头壳）。真正的缺陷是「同一个壳自己穿过自己」。
  // 所以必须分开统计，否则 186k 面的角色会立刻报出上万对「自交」，全是噪声。
  const triMesh = new Int32Array(triCount);
  glb.meshes.forEach((m, mi) => {
    const t0 = m.firstIndex / 3;
    const t1 = t0 + m.triangleCount;
    for (let t = t0; t < t1; t++) triMesh[t] = mi;
  });

  // ── 自交 ──
  const cell = Math.max(avgEdge * 2, 1e-4);
  const buckets = new Map();
  const triAabb = new Array(triCount);
  const bkey = (x, y, z) => `${x},${y},${z}`;
  for (let t = 0; t < triCount; t++) {
    if (areas[t] < EPS_AREA) continue;
    const aabb = aabbOf(triVerts(pos, idx[t * 3], idx[t * 3 + 1], idx[t * 3 + 2]));
    triAabb[t] = aabb;
    const x0 = Math.floor(aabb.min[0] / cell), x1 = Math.floor(aabb.max[0] / cell);
    const y0 = Math.floor(aabb.min[1] / cell), y1 = Math.floor(aabb.max[1] / cell);
    const z0 = Math.floor(aabb.min[2] / cell), z1 = Math.floor(aabb.max[2] / cell);
    const span = (x1 - x0 + 1) * (y1 - y0 + 1) * (z1 - z0 + 1);
    if (span > 512) continue; // 超大面（薄壳被拉长）跳过，否则会引爆内存
    for (let x = x0; x <= x1; x++)
      for (let y = y0; y <= y1; y++)
        for (let z = z0; z <= z1; z++) {
          const k = bkey(x, y, z);
          let arr = buckets.get(k);
          if (!arr) buckets.set(k, (arr = []));
          arr.push(t);
        }
  }

  const limit = opts.selfIntersectLimit ?? 20000;
  const selfPairs = [];
  const crossedPairs = [];
  const perMeshSelf = new Map();
  // 自交热点定位：只报「哪里出问题」不够，要能报「在这一件的哪一段」。
  // 每对相交三角形的中点按网格累积，结束后算包围盒 + 沿最长轴的 12 段直方图。
  const perMeshMid = new Map();
  const triCentroid = new Float64Array(triCount * 3);
  for (let t = 0; t < triCount; t++) {
    const [x0, y0, z0] = triAabb[t].min;
    const [x1, y1, z1] = triAabb[t].max;
    triCentroid[t * 3] = (x0 + x1) / 2;
    triCentroid[t * 3 + 1] = (y0 + y1) / 2;
    triCentroid[t * 3 + 2] = (z0 + z1) / 2;
  }
  // 去重不靠全局 Set（186k 面时对数量会冲到 1.7e7，超出 V8 Set 上限 2^24 而直接抛错）。
  // 改用「共享首格」规则：一对三角形只在其交集 AABB 的最小格处理一次，天然唯一。
  const sharedFirstCell = (a, b) => {
    const A = triAabb[a], B = triAabb[b];
    return [
      Math.max(Math.floor(A.min[0] / cell), Math.floor(B.min[0] / cell)),
      Math.max(Math.floor(A.min[1] / cell), Math.floor(B.min[1] / cell)),
      Math.max(Math.floor(A.min[2] / cell), Math.floor(B.min[2] / cell)),
    ];
  };
  for (const [k, arr] of buckets) {
    if (arr.length < 2) continue;
    const [kx, ky, kz] = k.split(",").map(Number);
    for (let i = 0; i < arr.length && selfPairs.length < limit; i++) {
      for (let j = i + 1; j < arr.length && selfPairs.length < limit; j++) {
        const a = arr[i], b = arr[j];
        // 共享顶点的相邻面不算自交
        const va = [idx[a * 3], idx[a * 3 + 1], idx[a * 3 + 2]];
        const vb = [idx[b * 3], idx[b * 3 + 1], idx[b * 3 + 2]];
        let shared = 0;
        for (const x of va) if (vb.includes(x)) shared++;
        if (shared > 0) continue;
        if (!aabbOverlap(triAabb[a], triAabb[b], 0)) continue;
        const fc = sharedFirstCell(a, b);
        if (fc[0] !== kx || fc[1] !== ky || fc[2] !== kz) continue;
        const ta = triVerts(pos, va[0], va[1], va[2]);
        const tb = triVerts(pos, vb[0], vb[1], vb[2]);
        if (!triTriIntersect(ta, tb)) continue;
        if (triMesh[a] !== triMesh[b]) {
          if (crossedPairs.length < 8) crossedPairs.push([triMesh[a], triMesh[b]]);
          continue;
        }
        selfPairs.push([a, b]);
        const mi = triMesh[a];
        perMeshSelf.set(mi, (perMeshSelf.get(mi) ?? 0) + 1);
        let mids = perMeshMid.get(mi);
        if (!mids) perMeshMid.set(mi, (mids = []));
        mids.push([
          (triCentroid[a * 3] + triCentroid[b * 3]) / 2,
          (triCentroid[a * 3 + 1] + triCentroid[b * 3 + 1]) / 2,
          (triCentroid[a * 3 + 2] + triCentroid[b * 3 + 2]) / 2,
        ]);
      }
    }
  }

  const boundaryByMesh = new Set();
  for (const rec of edgeMap.values()) if (rec.n === 1 && rec.t !== undefined) boundaryByMesh.add(triMesh[rec.t]);

  // ── 自交热点定位 ──
  // 只说「哪一件坏了」不足以动手；要说清「坏在这一件的哪一段」。
  // 对每个有自交的网格：算它自己的包围盒，把相交中点沿最长轴切 12 段，报出热点段。
  const meshBox = Array.from({ length: glb.meshes.length }, () => null);
  for (let t = 0; t < triCount; t++) {
    const mi = triMesh[t];
    const b = (meshBox[mi] ??= { min: [Infinity, Infinity, Infinity], max: [-Infinity, -Infinity, -Infinity] });
    const A = triAabb[t];
    for (let k = 0; k < 3; k++) {
      if (A.min[k] < b.min[k]) b.min[k] = A.min[k];
      if (A.max[k] > b.max[k]) b.max[k] = A.max[k];
    }
  }
  const localize = (mi, mids) => {
    const box = meshBox[mi];
    if (!box || !mids.length) return null;
    const size = [box.max[0] - box.min[0], box.max[1] - box.min[1], box.max[2] - box.min[2]];
    const axisIdx = size.indexOf(Math.max(...size));
    const axis = "xyz"[axisIdx];
    const lo = box.min[axisIdx];
    const span = Math.max(size[axisIdx], 1e-9);
    const NB = 12;
    const bins = new Array(NB).fill(0);
    let hotLo = NB, hotHi = -1;
    for (const m of mids) {
      const f = Math.min(NB - 1, Math.max(0, Math.floor(((m[axisIdx] - lo) / span) * NB)));
      bins[f]++;
      if (f < hotLo) hotLo = f;
      if (f > hotHi) hotHi = f;
    }
    return {
      axis,
      meshSize_mm: +(size[axisIdx] * 1000).toFixed(1),
      hotSpanPct: [Math.round((hotLo / NB) * 100), Math.round(((hotHi + 1) / NB) * 100)],
      hotBands: bins
        .map((n, i) => ({ n, i }))
        .filter((b) => b.n > 0)
        .map((b) => ({ fromPct: Math.round((b.i / NB) * 100), toPct: Math.round(((b.i + 1) / NB) * 100), count: b.n })),
    };
  };

  return {
    triangleCount: triCount,
    vertexCount: glb.vertexCount,
    meshCount: glb.meshes.length,
    degenerate,
    nonManifold,
    flippedEdges,
    flippedEdgeRatio: edgeMap.size ? flippedEdges / edgeMap.size : 0,
    boundaryEdges: boundary,
    openMeshCount: boundaryByMesh.size,
    duplicateVertices: duplicate,
    duplicateVertexRatio: glb.vertexCount ? duplicate / glb.vertexCount : 0,
    sameMeshSelfIntersect: selfPairs.length,
    selfIntersectByMesh: [...perMeshSelf.entries()]
      .sort((x, y) => y[1] - x[1])
      .slice(0, 12)
      .map(([mi, n]) => ({
        meshIndex: mi,
        name: glb.meshes[mi]?.name ?? null,
        material: glb.meshes[mi]?.material ?? null,
        triangles: glb.meshes[mi]?.triangleCount ?? null,
        pairs: n,
        pairRatio: glb.meshes[mi]?.triangleCount ? +(n / glb.meshes[mi].triangleCount).toFixed(4) : null,
        where: localize(mi, perMeshMid.get(mi) ?? []),
      })),
    crossMeshOverlapSample: crossedPairs,
    selfIntersectTruncated: selfPairs.length >= limit,
    selfIntersectSample: selfPairs.slice(0, 8),
    avgEdgeLength: avgEdge,
    cellSize: cell,
  };
}

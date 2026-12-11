/**
 * 拓扑族内核：**环带网格**（loop band）。
 *
 * 为什么需要它
 * ------------
 * 放样族（sweep / lathe / panel）的拓扑是「一圈截面 × 一根母线」的规则栅格：
 * 每条环线都是同一个截面的复制，网格上**不存在孔**。于是眼裂、口裂、鼻孔
 * 这些「脸上开个洞」的结构，只能靠另一张曲面盖上去——交界处必然留一条缝。
 *
 * 环带把这件事反过来：先给出**两条真实的闭环**（外缘、内缘），再在两者之间
 * 铺网格。内环就是孔本身。眼窝因此是脸的凹陷，而不是贴在脸上的补片。
 *
 * 关键性质（这三条是放样族做不到的，也是选它做第二个内核的理由）：
 * 1. 内环是**开放边界**，孔是真的孔；
 * 2. 中间层可以沿法线偏移，于是「外缘→内缘」之间能有凹槽、唇缘、鼻翼沟；
 * 3. 同名环的顶点**只分配一次**，两张相邻的环带共用同一批索引 → 共边零裂缝，
 *    这条是数学保证，不依赖容差。
 *
 * 坐标口径：全部为节点局部坐标（米），与其它 kind 一致。
 */

import * as THREE from "three";

/** 一条闭环。顶点顺序决定绕向；`closed` 为 true 时末点不与首点重复。 */
export interface TopoLoop {
  readonly id: string;
  readonly points: readonly (readonly [number, number, number])[];
}

/**
 * 椭圆环：`normal` 是环平面法线，`up` 是该平面内的「上」方向（决定 phase=0 落在哪）。
 * 两轴任意不平行即可，内部做正交化。
 */
export interface EllipseLoopSpec {
  readonly id: string;
  readonly center: readonly [number, number, number];
  readonly radii: readonly [number, number];
  readonly normal?: readonly [number, number, number];
  readonly up?: readonly [number, number, number];
  /** 环上点数（含首尾不重复）。建议 ≥ 24。 */
  readonly count: number;
  /** 起始相位（度）。0 = `up` 方向。 */
  readonly phaseDeg?: number;
}

/**
 * 杏仁环：上下半弧用不同半轴，在 ±x 两端形成**尖角**——眼角就是尖的。
 * `taper` 让内端（-x 侧）在 y 方向整体下移，做出外眼角上挑。
 */
export interface AlmondLoopSpec {
  readonly id: string;
  readonly center: readonly [number, number, number];
  /** [半宽, 上半高, 下半高]。 */
  readonly radii: readonly [number, number, number];
  readonly normal?: readonly [number, number, number];
  readonly up?: readonly [number, number, number];
  readonly count: number;
  /** 内端 y 偏移（米，负值下移）。 */
  readonly taper?: number;
  readonly phaseDeg?: number;
}

export type TopoLoopSpec = EllipseLoopSpec | AlmondLoopSpec;

function isAlmond(spec: TopoLoopSpec): spec is AlmondLoopSpec {
  return (spec.radii as readonly number[]).length === 3;
}

/** 由 spec 生成闭环顶点（节点局部坐标）。 */
export function sampleLoop(spec: TopoLoopSpec): TopoLoop {
  const normal = new THREE.Vector3(...(spec.normal ?? [0, 0, 1])).normalize();
  const upHint = new THREE.Vector3(...(spec.up ?? [0, 1, 0]));
  // 把 up 投到环平面内再正交化；退化时退回一个与法线不平行的轴。
  const up = upHint.clone().sub(normal.clone().multiplyScalar(upHint.dot(normal)));
  if (up.lengthSq() < 1e-10) up.set(1, 0, 0).sub(normal.clone().multiplyScalar(normal.x));
  if (up.lengthSq() < 1e-10) up.set(0, 0, 1).sub(normal.clone().multiplyScalar(normal.z));
  up.normalize();
  const right = new THREE.Vector3().crossVectors(up, normal).normalize();

  const count = Math.max(6, Math.min(Math.round(spec.count), 512));
  const phase = ((spec.phaseDeg ?? 0) * Math.PI) / 180;
  const center = new THREE.Vector3(...spec.center);
  const points: [number, number, number][] = [];

  if (isAlmond(spec)) {
    const [a, bUp, bDown] = spec.radii;
    const taper = spec.taper ?? 0;
    for (let i = 0; i < count; i++) {
      const theta = phase + (i / count) * Math.PI * 2;
      const cos = Math.cos(theta);
      const sin = Math.sin(theta);
      // 上下半弧不同半轴：sin>0 用 bUp，sin<0 用 bDown。两半在 sin=0 处相接，
      // 正是眼角——尖角是**有意保留**的，不是采样巧合。
      const b = sin >= 0 ? bUp : bDown;
      const x = cos * a;
      const y = sin * b + taper * (1 - cos) * 0.5;
      const p = center
        .clone()
        .addScaledVector(right, x)
        .addScaledVector(up, y);
      points.push([p.x, p.y, p.z]);
    }
    return { id: spec.id, points };
  }

  const [rx, ry] = spec.radii;
  for (let i = 0; i < count; i++) {
    const theta = phase + (i / count) * Math.PI * 2;
    const x = Math.cos(theta) * rx;
    const y = Math.sin(theta) * ry;
    const p = center.clone().addScaledVector(right, x).addScaledVector(up, y);
    points.push([p.x, p.y, p.z]);
  }
  return { id: spec.id, points };
}

/** 两张环之间的桥接：层数 + 沿外法线的深度剖面。 */
export interface LoopBandSpec {
  readonly outer: string;
  readonly inner: string;
  /** 层数（≥1）。层数越多，凹槽剖面越能贴合曲线。 */
  readonly rings?: number;
  /**
   * 沿「外→内」径向的深度剖面，单位米。正值沿**环带平均法线**向外鼓，负值向内凹。
   * 常用：眼窝 `(u) => -0.0035 * Math.sin(Math.PI * u)`。
   */
  readonly depth?: (u: number) => number;
  /**
   * 内外环点数不等时的重采样开关。缺省 `true`（按弧长把内环重采样到外环点数）。
   * 关掉则要求两者等长，不等直接抛——用来抓「本以为是同一条环」的笔误。
   */
  readonly resampleInner?: boolean;
}

export interface TopoMeshSpec {
  readonly loops: readonly TopoLoopSpec[];
  readonly bands: readonly LoopBandSpec[];
}

export interface TopoMeshResult {
  readonly geometry: THREE.BufferGeometry;
  /** 命名环 → 顶点索引表（孔边界、眼睑开合、表情驱动都读这个）。 */
  readonly loops: ReadonlyMap<string, readonly number[]>;
  readonly stats: {
    readonly vertexCount: number;
    readonly triangleCount: number;
    /** 只属于一个三角形的边数。等于所有孔边界与开口外缘的长度之和。 */
    readonly boundaryEdges: number;
    /** 被三个及以上三角形共享的边数。必须为 0。 */
    readonly nonManifoldEdges: number;
    /** 参与的环带数。 */
    readonly bandCount: number;
  };
}

/** 按弧长把闭环重采样到目标点数（首尾不重复）。 */
function resampleLoop(points: readonly (readonly [number, number, number])[], count: number): [number, number, number][] {
  const n = points.length;
  if (n === count) return points.map((p) => [p[0], p[1], p[2]]);
  // 累计弧长（闭合，最后一段回到首点）。
  const seg: number[] = [0];
  let total = 0;
  for (let i = 0; i < n; i++) {
    const a = points[i]!;
    const b = points[(i + 1) % n]!;
    total += Math.hypot(b[0] - a[0], b[1] - a[1], b[2] - a[2]);
    seg.push(total);
  }
  const out: [number, number, number][] = [];
  let cursor = 0;
  for (let k = 0; k < count; k++) {
    const target = (k / count) * total;
    while (cursor < n - 1 && seg[cursor + 1]! < target) cursor++;
    const a = points[cursor]!;
    const b = points[(cursor + 1) % n]!;
    const span = seg[cursor + 1]! - seg[cursor]! || 1;
    const f = (target - seg[cursor]!) / span;
    out.push([a[0] + (b[0] - a[0]) * f, a[1] + (b[1] - a[1]) * f, a[2] + (b[2] - a[2]) * f]);
  }
  return out;
}

/** 闭环的平均法线（Newell 法，对非平面环稳定）。 */
function loopNormal(points: readonly (readonly [number, number, number])[]): THREE.Vector3 {
  const n = new THREE.Vector3();
  const count = points.length;
  for (let i = 0; i < count; i++) {
    const a = points[i]!;
    const b = points[(i + 1) % count]!;
    n.x += (a[1] - b[1]) * (a[2] + b[2]);
    n.y += (a[2] - b[2]) * (a[0] + b[0]);
    n.z += (a[0] - b[0]) * (a[1] + b[1]);
  }
  if (n.lengthSq() < 1e-20) return new THREE.Vector3(0, 0, 1);
  return n.normalize();
}

/**
 * 生成环带网格。
 *
 * 顶点分配规则：每个 (loopId, ring) 只分配一次。外环 ring=0 由 `outer` 环占，
 * 内环 ring=rings 由 `inner` 环占；中间层命名 `${outer}>${inner}#${k}`。
 * 同名环被两张 band 引用时复用同一批索引（共边零裂缝）。
 */
export function buildTopoMesh(spec: TopoMeshSpec): TopoMeshResult {
  const loopById = new Map<string, TopoLoop>();
  for (const loopSpec of spec.loops) {
    const sampled = sampleLoop(loopSpec);
    if (loopById.has(sampled.id)) throw new Error(`topology: 环 id 重复 "${sampled.id}"`);
    loopById.set(sampled.id, sampled);
  }

  const positions: number[] = [];
  const uvs: number[] = [];
  const indices: number[] = [];
  const loopIndex = new Map<string, number[]>();
  const ringIndex = new Map<string, number[]>(); // `${bandKey}@${k}` → 顶点索引
  let triCount = 0;

  const allocate = (
    key: string,
    points: readonly (readonly [number, number, number])[],
    count: number,
    v: number,
  ): number[] => {
    const existing = loopIndex.get(key);
    if (existing) return existing;
    const list: number[] = [];
    for (let i = 0; i < count; i++) {
      const p = points[i]!;
      list.push(positions.length / 3);
      positions.push(p[0], p[1], p[2]);
      uvs.push(i / count, v);
    }
    loopIndex.set(key, list);
    return list;
  };

  for (const band of spec.bands) {
    const outerLoop = loopById.get(band.outer);
    const innerLoop = loopById.get(band.inner);
    if (!outerLoop) throw new Error(`topology: band 引用不存在的环 "${band.outer}"`);
    if (!innerLoop) throw new Error(`topology: band 引用不存在的环 "${band.inner}"`);

    const count = outerLoop.points.length;
    let innerPoints = innerLoop.points as readonly (readonly [number, number, number])[];
    if (innerPoints.length !== count) {
      if (band.resampleInner === false) {
        throw new Error(
          `topology: 环 "${band.outer}"(${count}) 与 "${band.inner}"(${innerPoints.length}) 点数不等，且关闭了重采样`,
        );
      }
      innerPoints = resampleLoop(innerPoints, count);
    }

    const rings = Math.max(1, Math.min(Math.round(band.rings ?? 2), 64));
    const depth = band.depth;
    // 环带平均法线：外内两个环法线的平均，用于深度剖面定向。
    const normal = loopNormal(outerLoop.points).add(loopNormal(innerPoints)).normalize();
    if (normal.lengthSq() < 1e-12) normal.set(0, 0, 1);

    // 分配各层顶点（外环复用命名环；中间层新建；内环复用命名环）。
    const ringVerts: number[][] = [];
    for (let k = 0; k <= rings; k++) {
      const u = k / rings;
      if (k === 0) {
        ringVerts.push(allocate(band.outer, outerLoop.points, count, 0));
        continue;
      }
      if (k === rings) {
        ringVerts.push(allocate(band.inner, innerPoints, count, 1));
        continue;
      }
      const key = `${band.outer}>${band.inner}#${k}`;
      const cached = ringIndex.get(key);
      if (cached) {
        ringVerts.push(cached);
        continue;
      }
      const layerPoints: [number, number, number][] = [];
      const shift = depth ? depth(u) : 0;
      for (let i = 0; i < count; i++) {
        const a = outerLoop.points[i]!;
        const b = innerPoints[i]!;
        layerPoints.push([
          a[0] + (b[0] - a[0]) * u + normal.x * shift,
          a[1] + (b[1] - a[1]) * u + normal.y * shift,
          a[2] + (b[2] - a[2]) * u + normal.z * shift,
        ]);
      }
      const verts = allocate(key, layerPoints, count, u);
      ringIndex.set(key, verts);
      ringVerts.push(verts);
    }

    // 连接四边形：只在相邻层之间。
    for (let k = 0; k < rings; k++) {
      const A = ringVerts[k]!;
      const B = ringVerts[k + 1]!;
      for (let i = 0; i < count; i++) {
        const i2 = (i + 1) % count;
        const a0 = A[i]!;
        const a1 = A[i2]!;
        const b0 = B[i]!;
        const b1 = B[i2]!;
        indices.push(a0, a1, b0, a1, b1, b0);
        triCount += 2;
      }
    }
  }

  const geometry = new THREE.BufferGeometry();
  geometry.setAttribute("position", new THREE.Float32BufferAttribute(positions, 3));
  geometry.setAttribute("uv", new THREE.Float32BufferAttribute(uvs, 2));
  geometry.setIndex(indices);
  geometry.computeVertexNormals();

  // 边统计：只属 1 个三角形 = 孔边界（这是环带的正常产物，不补面）；
  // 属 ≥3 个三角形 = 非流形，属于缺陷，必须为 0。
  const edgeCount = new Map<string, number>();
  for (let t = 0; t < indices.length; t += 3) {
    const tri = [indices[t]!, indices[t + 1]!, indices[t + 2]!];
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
    loops: new Map([...loopIndex].map(([key, value]) => [key, value])),
    stats: {
      vertexCount: positions.length / 3,
      triangleCount: triCount,
      boundaryEdges,
      nonManifoldEdges,
      bandCount: spec.bands.length,
    },
  };
}

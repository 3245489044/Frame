/**
 * 实体内核 · 屋面壳 `roofShell`：由屋面平面拓扑解生成**闭合屋面壳**（上表面 + 下表面 + 边界封边）。
 *
 * 输入 `planes` 为若干共面凸多边形（俯视逆时针，法线朝上），平面之间在屋脊 / 戗脊处共用顶点坐标
 * 即可自动焊接成一体：
 * - 上表面 = 各平面扇三角；
 * - 下表面 = 同一多边形沿 **−Y 竖向偏移 thickness**（共享屋脊顶点的底面顶点同坐标 → 屋脊处天然闭合，
 *   不会像沿各自法线偏移那样在脊线开口）；
 * - 封边 = 只属于一个平面的边界边（檐口 / 博风）生成竖向侧壁；水平边界边（檐口）可额外下垂
 *   `eaveFasciaMeters`（封檐板 / 椽飞下挂），其底面顶点同步下垂，保持闭合。
 *
 * 体积不变量：无檐口下垂时，闭合壳体积 = 屋面水平投影面积 × thickness。
 */

import { SolidMeshBuilder } from "./mesh.js";
import type { SolidBuildOptions, SolidMesh, Vec3 } from "./types.js";

export interface SolidRoofPlane {
  /** 共面凸多边形顶点（米），俯视逆时针；法线须朝上（y > 0）。 */
  readonly points: readonly Vec3[];
}

export interface RoofShellOptions extends SolidBuildOptions {
  /** 屋面壳厚度（米，沿 −Y 竖向）。 */
  readonly thickness: number;
  /** 檐口（水平边界边）额外下垂量（米），默认 0。 */
  readonly eaveFasciaMeters?: number;
  /** 山墙 rake / 戗脊边界（斜边界边）额外下垂量（米），默认 0；同顶点同时属檐口时取两者较大值，保持壳闭合。 */
  readonly rakeFasciaMeters?: number;
  /** 是否生成下表面（檐下皮），默认 true；false 时仅上表面 + 封边（不水密）。 */
  readonly soffit?: boolean;
  /**
   * 檐角起翘量（米，默认 0 = 不起翘）：沿檐口水平边界细分并抬升近四角处边界顶点，
   * 顶点按离最近转角距离二次衰减；上表面允许局部非平面（仍逐三角朝上），下表面 / 封边跟随保持水密。
   */
  readonly eaveUpturnMeters?: number;
  /** 起翘衰减半径（米）；缺省 = 0.42 × min(檐口投影宽, 深)。 */
  readonly eaveUpturnFalloffMeters?: number;
}

/** RoofDeck 核心别名：roofShell 即连续水密屋面壳（顶/底/fascia/rake 封边；多平面共坐标自动焊接）。 */
export type RoofDeckOptions = RoofShellOptions;

const EPS = 1e-9;

const sub = (a: Vec3, b: Vec3): Vec3 => [a[0] - b[0], a[1] - b[1], a[2] - b[2]];
const cross = (a: Vec3, b: Vec3): Vec3 => [
  a[1] * b[2] - a[2] * b[1],
  a[2] * b[0] - a[0] * b[2],
  a[0] * b[1] - a[1] * b[0],
];
const dot = (a: Vec3, b: Vec3): number => a[0] * b[0] + a[1] * b[1] + a[2] * b[2];
const len = (a: Vec3): number => Math.hypot(a[0], a[1], a[2]);

function normalize(a: Vec3): Vec3 {
  const l = len(a);
  if (!(l > 1e-12)) return [0, 0, 0];
  return [a[0] / l, a[1] / l, a[2] / l];
}

/** 平面法线（Newell 法）与二倍面积。 */
function planeNormal(points: readonly Vec3[]): Vec3 {
  let nx = 0;
  let ny = 0;
  let nz = 0;
  const n = points.length;
  for (let i = 0; i < n; i++) {
    const a = points[i] as Vec3;
    const b = points[(i + 1) % n] as Vec3;
    nx += (a[1] - b[1]) * (a[2] + b[2]);
    ny += (a[2] - b[2]) * (a[0] + b[0]);
    nz += (a[0] - b[0]) * (a[1] + b[1]);
  }
  return [nx, ny, nz];
}

interface OrientedPlane {
  readonly points: readonly Vec3[];
  readonly normal: Vec3;
  readonly topIds: readonly number[];
}

/** XZ 投影下 (a, b, c) 的有向二倍面积（>0 = 逆时针）。 */
function cross2XZ(a: Vec3, b: Vec3, c: Vec3): number {
  return (b[0] - a[0]) * (c[2] - a[2]) - (b[2] - a[2]) * (c[0] - a[0]);
}

/**
 * 平面环（XZ 投影）的三角化，返回按环序排列的顶点下标三元组。
 * - 无共线细分点（普通凸多边形）→ 恒走「首顶点扇形」`[0, i, i+1]`（与旧 `polygon(ids)` 逐位一致，零漂移）；
 * - 存在共线点（檐口起翘把水平边界边细分后，檐边上多出若干共线顶点）：扇形三角化必然产生 XZ 面积 0 的
 *   退片（檐边被拉成一根「弦」或一片竖直檐幕，起翘曲线从顶面丢失）；两侧同时被细分时任何扇心都会退化
 *   → 改用 XZ 平面耳切（Ear Clipping）：每次切下「凸且不含其它环点」的耳，优先面积最大者（避免细长针片），
 *   共线尖角自动跳过（不产生退化三角）。凸多边形任一耳切结果都是合法三角化，逐段贴合檐边折线。
 */
export function triangulateRoofRingXZ(points: readonly Vec3[]): Array<readonly [number, number, number]> {
  const n = points.length;
  if (n === 3) return [[0, 1, 2]];
  let collinear = false;
  for (let i = 0; i < n; i += 1) {
    const a = points[(i + n - 1) % n] as Vec3;
    const b = points[i] as Vec3;
    const c = points[(i + 1) % n] as Vec3;
    if (Math.abs(cross2XZ(a, b, c)) <= 1e-9) {
      collinear = true;
      break;
    }
  }
  if (!collinear) {
    const tris: Array<readonly [number, number, number]> = [];
    for (let i = 1; i + 1 < n; i += 1) tris.push([0, i, i + 1]);
    return tris;
  }
  let signed = 0;
  for (let i = 0; i < n; i += 1) {
    const a = points[i] as Vec3;
    const b = points[(i + 1) % n] as Vec3;
    signed += a[0] * b[2] - b[0] * a[2];
  }
  const sign = signed > 0 ? 1 : -1;
  const ring: number[] = [];
  for (let i = 0; i < n; i += 1) ring.push(i);
  const inTri = (p: Vec3, a: Vec3, b: Vec3, c: Vec3): boolean => {
    const d1 = cross2XZ(a, b, p) * sign;
    const d2 = cross2XZ(b, c, p) * sign;
    const d3 = cross2XZ(c, a, p) * sign;
    return d1 >= -1e-12 && d2 >= -1e-12 && d3 >= -1e-12;
  };
  const tris: Array<readonly [number, number, number]> = [];
  while (ring.length > 3) {
    const m = ring.length;
    let bestPos = -1;
    let bestScore = 0;
    let fallbackPos = -1;
    let fallbackScore = 1e-12;
    for (let p = 0; p < m; p += 1) {
      const ia = ring[(p + m - 1) % m] as number;
      const ib = ring[p] as number;
      const ic = ring[(p + 1) % m] as number;
      const a = points[ia] as Vec3;
      const b = points[ib] as Vec3;
      const c = points[ic] as Vec3;
      const cr = cross2XZ(a, b, c) * sign;
      if (!(cr > 1e-12)) continue;
      if (cr > fallbackScore) {
        fallbackScore = cr;
        fallbackPos = p;
      }
      let blocked = false;
      for (const q of ring) {
        if (q === ia || q === ib || q === ic) continue;
        if (inTri(points[q] as Vec3, a, b, c)) {
          blocked = true;
          break;
        }
      }
      if (blocked) continue;
      if (cr > bestScore) {
        bestScore = cr;
        bestPos = p;
      }
    }
    if (bestPos < 0) bestPos = fallbackPos; // 无严格耳：取最大凸角（防御退化环）
    if (bestPos < 0) {
      // 全为共线/凹点（退化环）：丢弃一个共线顶点，不再产生面片
      ring.splice(0, 1);
      continue;
    }
    tris.push([ring[(bestPos + m - 1) % m] as number, ring[bestPos] as number, ring[(bestPos + 1) % m] as number]);
    ring.splice(bestPos, 1);
  }
  if (ring.length === 3) tris.push([ring[0] as number, ring[1] as number, ring[2] as number]);
  return tris;
}

/** 生成闭合屋面壳。 */
export function roofShell(planes: readonly SolidRoofPlane[], options: RoofShellOptions): SolidMesh {
  const thickness = options.thickness;
  if (!(typeof thickness === "number") || !Number.isFinite(thickness) || thickness <= 0) {
    throw new Error(`roofShell: thickness 必须为正有限数，当前 ${String(thickness)}`);
  }
  const fascia = options.eaveFasciaMeters ?? 0;
  if (!(typeof fascia === "number") || !Number.isFinite(fascia) || fascia < 0) {
    throw new Error(`roofShell: eaveFasciaMeters 必须为非负有限数，当前 ${String(fascia)}`);
  }
  const rakeFascia = options.rakeFasciaMeters ?? 0;
  if (!(typeof rakeFascia === "number") || !Number.isFinite(rakeFascia) || rakeFascia < 0) {
    throw new Error(`roofShell: rakeFasciaMeters 必须为非负有限数，当前 ${String(rakeFascia)}`);
  }
  const soffit = options.soffit ?? true;
  const upturn = options.eaveUpturnMeters ?? 0;
  if (!(typeof upturn === "number") || !Number.isFinite(upturn) || upturn < 0) {
    throw new Error(`roofShell: eaveUpturnMeters 必须为非负有限数，当前 ${String(upturn)}`);
  }
  if (planes.length === 0) throw new Error("roofShell: planes 为空");

  // 檐角起翘预处理：先把檐口（水平边界）边细分成小段，再把近转角边界顶点按二次衰减抬升；
  // 只动边界（檐口 / 博风）顶点，相邻屋面共享的脊线 / 戗脊顶点保持不变。
  const keyOf = (p: Vec3): string => `${Math.round(p[0] * 1e5)}|${Math.round(p[1] * 1e5)}|${Math.round(p[2] * 1e5)}`;
  let rawPlanes: readonly (readonly Vec3[])[] = planes.map((p) => p.points);
  if (upturn > 0) {
    const edgeCountsOf = (lists: readonly (readonly Vec3[])[]): Map<string, number> => {
      const map = new Map<string, number>();
      for (const pts of lists) {
        for (let i = 0; i < pts.length; i++) {
          const a = keyOf(pts[i] as Vec3);
          const b = keyOf(pts[(i + 1) % pts.length] as Vec3);
          const key = a < b ? `${a}~${b}` : `${b}~${a}`;
          map.set(key, (map.get(key) ?? 0) + 1);
        }
      }
      return map;
    };
    const originalCounts = edgeCountsOf(rawPlanes);
    const subdivided = rawPlanes.map((pts) => {
      const out: Vec3[] = [];
      for (let i = 0; i < pts.length; i++) {
        const a = pts[i] as Vec3;
        const b = pts[(i + 1) % pts.length] as Vec3;
        out.push(a);
        const ka = keyOf(a);
        const kb = keyOf(b);
        const key = ka < kb ? `${ka}~${kb}` : `${kb}~${ka}`;
        const boundary = (originalCounts.get(key) ?? 0) === 1;
        const horizontal = Math.abs(a[1] - b[1]) <= 1e-6;
        const segLen = Math.hypot(b[0] - a[0], b[2] - a[2]);
        if (boundary && horizontal && segLen > 0.6) {
          const nSeg = Math.min(10, Math.max(2, Math.ceil(segLen / 0.45)));
          for (let k = 1; k < nSeg; k++) {
            const t = k / nSeg;
            out.push([a[0] + (b[0] - a[0]) * t, a[1], a[2] + (b[2] - a[2]) * t]);
          }
        }
      }
      return out;
    });
    const newCounts = edgeCountsOf(subdivided);
    const boundaryKeys = new Set<string>();
    for (const pts of subdivided) {
      for (let i = 0; i < pts.length; i++) {
        const a = pts[i] as Vec3;
        const b = pts[(i + 1) % pts.length] as Vec3;
        const ka = keyOf(a);
        const kb = keyOf(b);
        const key = ka < kb ? `${ka}~${kb}` : `${kb}~${ka}`;
        if ((newCounts.get(key) ?? 0) === 1) {
          boundaryKeys.add(ka);
          boundaryKeys.add(kb);
        }
      }
    }
    let minX = Infinity;
    let maxX = -Infinity;
    let minZ = Infinity;
    let maxZ = -Infinity;
    for (const pts of subdivided) {
      for (const p of pts) {
        if (p[0] < minX) minX = p[0];
        if (p[0] > maxX) maxX = p[0];
        if (p[2] < minZ) minZ = p[2];
        if (p[2] > maxZ) maxZ = p[2];
      }
    }
    const spanX = Math.max(1e-6, maxX - minX);
    const spanZ = Math.max(1e-6, maxZ - minZ);
    const falloffRaw = options.eaveUpturnFalloffMeters;
    const falloff = falloffRaw !== undefined && Number.isFinite(falloffRaw) && falloffRaw > 0
      ? falloffRaw
      : 0.42 * Math.min(spanX, spanZ);
    rawPlanes = subdivided.map((pts) =>
      pts.map((p) => {
        if (!boundaryKeys.has(keyOf(p))) return p;
        const dx = Math.min(p[0] - minX, maxX - p[0]);
        const dz = Math.min(p[2] - minZ, maxZ - p[2]);
        const dist = dx + dz;
        if (dist >= falloff) return p;
        const w = 1 - dist / falloff;
        return [p[0], p[1] + upturn * w * w, p[2]] as Vec3;
      }),
    );
  }

  const builder = new SolidMeshBuilder();
  const oriented: OrientedPlane[] = [];
  for (let pi = 0; pi < planes.length; pi++) {
    const raw = rawPlanes[pi] as readonly Vec3[];
    if (raw.length < 3) throw new Error(`roofShell: 平面 #${pi} 顶点不足 3`);
    let normal = planeNormal(raw);
    const l = len(normal);
    if (l <= 1e-12) throw new Error(`roofShell: 平面 #${pi} 退化（面积为零）`);
    normal = [normal[0] / l, normal[1] / l, normal[2] / l];
    // 屋面平面必须朝上（法线 y 分量 > 0）；反了就翻转顶点序
    let points: readonly Vec3[] = raw;
    if (normal[1] < 0) {
      points = [...raw].reverse();
      normal = [-normal[0], -normal[1], -normal[2]];
    }
    if (!(normal[1] > EPS)) throw new Error(`roofShell: 平面 #${pi} 非朝上（法线 y=${normal[1].toFixed(4)}），屋面壳不收竖直面`);
    // 共面 / 凸性校验：起翘允许上表面局部非平面，此时跳过共面严格校验（XZ 投影凸性仍由输入保证）
    const p0 = points[0] as Vec3;
    if (upturn <= 0) {
      for (let i = 1; i < points.length; i++) {
        const p = points[i] as Vec3;
        const dist = Math.abs(dot(sub(p, p0), normal));
        if (dist > 1e-5) throw new Error(`roofShell: 平面 #${pi} 不共面（顶点偏离 ${dist.toExponential(2)} m）`);
      }
      // 凸性校验
      const n = points.length;
      for (let i = 0; i < n; i++) {
        const a = points[i] as Vec3;
        const b = points[(i + 1) % n] as Vec3;
        const c = points[(i + 2) % n] as Vec3;
        const turn = dot(cross(sub(b, a), sub(c, b)), normal);
        if (turn < -1e-9) throw new Error(`roofShell: 平面 #${pi} 非凸（顶点 ${i} 处内凹）`);
      }
    }
    const topIds = points.map((p) => builder.vertex(p[0], p[1], p[2]));
    oriented.push({ points, normal, topIds });
  }

  // 边界边统计：无向边只出现一次 = 边界（檐口 / 博风）
  const edgeCount = new Map<string, number>();
  const boundaryEdges: { a: number; b: number; pa: Vec3; pb: Vec3 }[] = [];
  for (const plane of oriented) {
    const ids = plane.topIds;
    for (let i = 0; i < ids.length; i++) {
      const a = ids[i] as number;
      const b = ids[(i + 1) % ids.length] as number;
      const key = a < b ? `${a}|${b}` : `${b}|${a}`;
      edgeCount.set(key, (edgeCount.get(key) ?? 0) + 1);
    }
  }
  for (const plane of oriented) {
    const ids = plane.topIds;
    for (let i = 0; i < ids.length; i++) {
      const a = ids[i] as number;
      const b = ids[(i + 1) % ids.length] as number;
      const key = a < b ? `${a}|${b}` : `${b}|${a}`;
      if ((edgeCount.get(key) ?? 0) === 1) {
        boundaryEdges.push({ a, b, pa: plane.points[i] as Vec3, pb: plane.points[(i + 1) % ids.length] as Vec3 });
      }
    }
  }

  // 边界顶点下垂：水平边界（檐口）用 eaveFasciaMeters，斜边界（山墙 rake / 戗脊）用 rakeFasciaMeters；
  // 同一顶点同时落在两类边界（檐角）时取较大值，避免壳面在角点出现上下错位。
  const dropByVertex = new Map<number, number>();
  const noteDrop = (topId: number, drop: number): void => {
    if (!(drop > 0)) return;
    const prev = dropByVertex.get(topId) ?? 0;
    if (drop > prev) dropByVertex.set(topId, drop);
  };
  if (fascia > 0 || rakeFascia > 0) {
    for (const edge of boundaryEdges) {
      const horizontal = Math.abs(edge.pa[1] - edge.pb[1]) <= 1e-6;
      const drop = horizontal ? fascia : rakeFascia;
      noteDrop(edge.a, drop);
      noteDrop(edge.b, drop);
    }
  }
  // 底面顶点：按顶面顶点编号建立（同顶面顶点 → 同底面顶点，屋脊共享一致）
  const bottomByTop = new Map<number, number>();
  const bottomIdOf = (topId: number, p: Vec3): number => {
    const existing = bottomByTop.get(topId);
    if (existing !== undefined) return existing;
    const drop = dropByVertex.get(topId) ?? 0;
    const id = builder.vertex(p[0], p[1] - thickness - drop, p[2]);
    bottomByTop.set(topId, id);
    return id;
  };

  for (const plane of oriented) {
    const ids = plane.topIds;
    // 三角化：普通平面 → 首顶点扇形（与旧 polygon(ids) 逐位一致）；起翘细分后的檐边平面 → XZ 耳切（见 triangulateRoofRingXZ）。
    const tris = triangulateRoofRingXZ(plane.points);
    for (const [a, b, c] of tris) {
      builder.triangle(ids[a] as number, ids[b] as number, ids[c] as number, plane.normal);
    }
    if (soffit) {
      const down: Vec3 = [-plane.normal[0], -plane.normal[1], -plane.normal[2]];
      const bottoms = ids.map((id, k) => bottomIdOf(id, plane.points[k] as Vec3));
      for (const [a, b, c] of tris) {
        builder.triangle(bottoms[a] as number, bottoms[b] as number, bottoms[c] as number, down);
      }
    }
  }

  // 封边：边界边竖向侧壁（朝上法线面在 XZ 俯视下为顺时针，外法线 = (−ez, 0, ex)，水平向外）
  for (const edge of boundaryEdges) {
    const topA = edge.a;
    const topB = edge.b;
    const botA = bottomIdOf(topA, edge.pa);
    const botB = bottomIdOf(topB, edge.pb);
    const e = sub(edge.pb, edge.pa);
    const outward = normalize([-e[2], 0, e[0]]);
    builder.polygon([topA, topB, botB, botA], outward);
  }
  return builder.build(options);
}
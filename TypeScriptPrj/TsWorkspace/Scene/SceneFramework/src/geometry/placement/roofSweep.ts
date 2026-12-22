/**
 * 几何内核 · 屋面边界扫掠 `roofSweep` + 参数化角翼 `roofCornerWing`（P3）。
 *
 * 纪律：纯几何、零 THREE、零随机、零产品依赖；只产出 `SolidMesh`。
 * - `roofSweep`：沿任意 3D 折线 / 曲线路径扫掠闭合凸截面，截面局部 x 沿路径水平法向、y 沿路径法向上；
 *   端部自动封口（closedPath=false 时），相邻段共享环顶点，产物水密；
 * - `roofCornerWing`：由角点 + 檐线方向 + 起翘曲线参数生成翼角翘头（替代预烘 `eave_up_L/R` 刚体）。
 *   起翘段沿檐线外延方向以 y(s)=upturn·clamp(s/forward,0,1)^curvature 抬升，基部向内回搭 backLength。
 *
 * 用于 eave / ridge / hip / rake 的梁、椽、滴水、脊帽、博风与翼角扫掠；复用 `SolidMeshBuilder` 的焊接与硬边标签。
 */

import { SolidMeshBuilder } from "../solid/mesh.js";
import type { SolidMesh } from "../solid/types.js";

export type SweepVec2 = readonly [number, number];
export type SweepVec3 = readonly [number, number, number];

/** 扫掠截面：闭合凸多边形（局部 x = 横向、y = 向上；自动校正为逆时针）。 */
export interface RoofSweepProfile {
  readonly points: readonly SweepVec2[];
  readonly materialSlot?: string;
}

export interface RoofSweepOptions {
  readonly profile: RoofSweepProfile;
  /** 路径首尾相接（环形檐口 / 箍头）；true 时不加端盖并连接末环→首环。默认 false。 */
  readonly closedPath?: boolean;
  /** 端盖开关（仅开放路径有效），默认 true。 */
  readonly capEnds?: boolean;
  /** 全局上方向参考（默认 [0,1,0]）；路径切线不得与其平行。 */
  readonly upHint?: SweepVec3;
  readonly hardEdgeAngleDeg?: number;
  readonly materialSlot?: string;
}

/** 矩形截面（居中于路径点：x∈[-w/2,w/2]，y∈[-h/2,h/2]）。 */
export function roofSweepRectProfile(width: number, height: number, materialSlot?: string): RoofSweepProfile {
  if (!(width > 0) || !Number.isFinite(width)) throw new Error(`roofSweepRectProfile: width 须为正有限数，当前 ${String(width)}`);
  if (!(height > 0) || !Number.isFinite(height)) throw new Error(`roofSweepRectProfile: height 须为正有限数，当前 ${String(height)}`);
  const w = width / 2;
  const h = height / 2;
  return {
    points: [[-w, -h], [w, -h], [w, h], [-w, h]],
    ...(materialSlot !== undefined ? { materialSlot } : {}),
  };
}

/** 声明式截面形状：矩形梁 / 滴水、三角脊帽、梯形压顶。 */
export type RoofSweepShape = "rect" | "triangle" | "trapezoid";

/**
 * 按声明形状构造居中凸截面（底边在 y=−h/2，顶在 y=+h/2；底宽 width，顶宽 topWidth）：
 * - rect：底宽 = 顶宽 = width；
 * - triangle：底宽 width，顶宽 0（顶点居中）；
 * - trapezoid：底宽 width，顶宽 topWidth（0 < topWidth ≤ width，保证凸）。
 */
export function roofSweepProfile(
  shape: RoofSweepShape,
  width: number,
  height: number,
  topWidth?: number,
  materialSlot?: string,
): RoofSweepProfile {
  if (!(width > 0) || !Number.isFinite(width)) throw new Error(`roofSweepProfile: width 须为正有限数，当前 ${String(width)}`);
  if (!(height > 0) || !Number.isFinite(height)) throw new Error(`roofSweepProfile: height 须为正有限数，当前 ${String(height)}`);
  const w = width / 2;
  const h = height / 2;
  if (shape === "rect") return roofSweepRectProfile(width, height, materialSlot);
  if (shape === "triangle") {
    return {
      points: [[-w, -h], [w, -h], [0, h]],
      ...(materialSlot !== undefined ? { materialSlot } : {}),
    };
  }
  if (shape === "trapezoid") {
    const tw = topWidth ?? width;
    if (!(tw > 0) || !Number.isFinite(tw) || tw > width + EPS) {
      throw new Error(`roofSweepProfile: trapezoid 顶宽 topWidth=${String(topWidth)} 须在 (0, width=${width}] 内`);
    }
    const t = tw / 2;
    return {
      points: [[-w, -h], [w, -h], [t, h], [-t, h]],
      ...(materialSlot !== undefined ? { materialSlot } : {}),
    };
  }
  throw new Error(`roofSweepProfile: 未知截面形状 "${String(shape)}"`);
}

const EPS = 1e-9;

const sub3 = (a: SweepVec3, b: SweepVec3): SweepVec3 => [a[0] - b[0], a[1] - b[1], a[2] - b[2]];
const add3 = (a: SweepVec3, b: SweepVec3): SweepVec3 => [a[0] + b[0], a[1] + b[1], a[2] + b[2]];
const scale3 = (a: SweepVec3, s: number): SweepVec3 => [a[0] * s, a[1] * s, a[2] * s];
const cross3 = (a: SweepVec3, b: SweepVec3): SweepVec3 => [
  a[1] * b[2] - a[2] * b[1],
  a[2] * b[0] - a[0] * b[2],
  a[0] * b[1] - a[1] * b[0],
];
const dot3 = (a: SweepVec3, b: SweepVec3): number => a[0] * b[0] + a[1] * b[1] + a[2] * b[2];
const len3 = (a: SweepVec3): number => Math.hypot(a[0], a[1], a[2]);

function normalize3(a: SweepVec3): SweepVec3 {
  const l = len3(a);
  if (!(l > EPS)) return [0, 0, 0];
  return [a[0] / l, a[1] / l, a[2] / l];
}

/** 规范化截面：校验凸性 / 面积非零并按逆时针（有符号面积 > 0）整理。 */
function normalizeProfile(profile: RoofSweepProfile): readonly SweepVec2[] {
  const raw = profile.points;
  if (!Array.isArray(raw) || raw.length < 3) throw new Error("roofSweep: 截面至少需要 3 个点");
  for (const p of raw) {
    if (!Number.isFinite(p[0]) || !Number.isFinite(p[1])) throw new Error("roofSweep: 截面点含非有限数");
  }
  let area2 = 0;
  for (let i = 0; i < raw.length; i += 1) {
    const a = raw[i]!;
    const b = raw[(i + 1) % raw.length]!;
    area2 += a[0] * b[1] - b[0] * a[1];
  }
  if (Math.abs(area2) <= EPS) throw new Error("roofSweep: 截面面积为零");
  const pts = area2 > 0 ? raw : [...raw].reverse();
  const n = pts.length;
  for (let i = 0; i < n; i += 1) {
    const a = pts[i]!;
    const b = pts[(i + 1) % n]!;
    const c = pts[(i + 2) % n]!;
    const turn = (b[0] - a[0]) * (c[1] - b[1]) - (b[1] - a[1]) * (c[0] - b[0]);
    if (turn < -1e-9) throw new Error(`roofSweep: 截面非凸（顶点 ${i} 内凹）`);
  }
  return pts;
}

interface SweepFrame {
  readonly right: SweepVec3;
  readonly up: SweepVec3;
}

function frameAt(path: readonly SweepVec3[], i: number, closed: boolean, upHint: SweepVec3): SweepFrame {
  const n = path.length;
  const cur = path[i]!;
  const prev = closed ? path[(i - 1 + n) % n]! : path[Math.max(0, i - 1)]!;
  const next = closed ? path[(i + 1) % n]! : path[Math.min(n - 1, i + 1)]!;
  // 用单位入/出方向的角平分线做切线：折角处得到对称的斜接平面，且不受相邻段长度差影响。
  const tIn = normalize3(sub3(cur, prev));
  const tOut = normalize3(sub3(next, cur));
  let tangent = normalize3(add3(tIn, tOut));
  if (len3(tangent) <= EPS) {
    // 180° 折返或端点退化：退回有效一侧方向
    tangent = len3(tOut) > EPS ? tOut : tIn;
  }
  if (len3(tangent) <= EPS) throw new Error(`roofSweep: 路径点 #${i} 切线退化（相邻点重合）`);
  const right = normalize3(cross3(tangent, upHint));
  if (len3(right) <= EPS) throw new Error(`roofSweep: 路径点 #${i} 切线与 upHint 平行，无法建立截面坐标系`);
  const up = normalize3(cross3(right, tangent));

  // 折角斜接拉伸：截面环切在斜接平面上，沿弯折平面方向需乘 1/cosθ（θ = 切线与单段方向夹角），
  // 否则两端环均为 45° 旋转会把整段梁横向压窄成 cosθ 倍（闭合矩形檐口体积掉到 1/√2）。
  const cosTheta = dot3(tangent, tOut);
  if (cosTheta > 0.25 && cosTheta < 1 - 1e-9) {
    const bendRaw = sub3(tOut, scale3(tangent, cosTheta));
    const bend = normalize3(bendRaw);
    if (len3(bend) > EPS) {
      const stretch = (vec: SweepVec3): SweepVec3 => {
        const vb = dot3(vec, bend);
        return add3(sub3(vec, scale3(bend, vb)), scale3(bend, vb / cosTheta));
      };
      return { right: stretch(right), up: stretch(up) };
    }
  }
  return { right, up };
}

/** 沿 3D 路径扫掠闭合凸截面 → 水密 SolidMesh。 */
export function roofSweep(path: readonly SweepVec3[], options: RoofSweepOptions): SolidMesh {
  if (!Array.isArray(path) || path.length < 2) throw new Error("roofSweep: 路径至少需要 2 个点");
  for (const p of path) {
    if (!Number.isFinite(p[0]) || !Number.isFinite(p[1]) || !Number.isFinite(p[2])) {
      throw new Error("roofSweep: 路径点含非有限数");
    }
  }
  const closed = options.closedPath ?? false;
  if (closed && path.length < 3) throw new Error("roofSweep: 闭合路径至少需要 3 个点");
  const capEnds = options.capEnds ?? true;
  const upHint = normalize3(options.upHint ?? [0, 1, 0]);
  if (len3(upHint) <= EPS) throw new Error("roofSweep: upHint 不能为零向量");
  const profile = normalizeProfile(options.profile);
  const materialSlot = options.materialSlot ?? options.profile.materialSlot ?? "default";

  const builder = new SolidMeshBuilder();
  const n = path.length;
  const m = profile.length;
  const rings: number[][] = [];
  const ringPts: SweepVec3[][] = [];
  const frames: SweepFrame[] = [];
  for (let i = 0; i < n; i += 1) {
    const p = path[i]!;
    const fr = frameAt(path, i, closed, upHint);
    frames.push(fr);
    const ring: number[] = [];
    const pts: SweepVec3[] = [];
    for (const [sx, sy] of profile) {
      const q = add3(add3(p, scale3(fr.right, sx)), scale3(fr.up, sy));
      ring.push(builder.vertex(q[0], q[1], q[2]));
      pts.push(q);
    }
    rings.push(ring);
    ringPts.push(pts);
  }

  // 截面边外法向（局部 2D）：CCW 多边形边 j→j2 的外侧 = 边方向顺时针转 90° → (dy, −dx)。
  const out2d: SweepVec2[] = [];
  for (let j = 0; j < m; j += 1) {
    const a = profile[j]!;
    const b = profile[(j + 1) % m]!;
    const dx = b[0] - a[0];
    const dy = b[1] - a[1];
    const l = Math.hypot(dx, dy);
    out2d.push(l > EPS ? [dy / l, -dx / l] : [0, 0]);
  }

  // 侧面：每段环间按截面边围成四边形；法线由两环平均截面系的 2D 外法向映射而来。
  const segCount = closed ? n : n - 1;
  for (let i = 0; i < segCount; i += 1) {
    const i2 = (i + 1) % n;
    const a = rings[i]!;
    const b = rings[i2]!;
    const f0 = frames[i]!;
    const f1 = frames[i2]!;
    const rAvg = normalize3(add3(f0.right, f1.right));
    const uAvg = normalize3(add3(f0.up, f1.up));
    for (let j = 0; j < m; j += 1) {
      const j2 = (j + 1) % m;
      const ids = [a[j]!, a[j2]!, b[j2]!, b[j]!];
      const [ox, oy] = out2d[j]!;
      let normal = normalize3(add3(scale3(rAvg, ox), scale3(uAvg, oy)));
      if (len3(normal) <= EPS) {
        const apts = ringPts[i]!;
        const bpts = ringPts[i2]!;
        normal = normalize3(cross3(sub3(apts[j2]!, apts[j]!), sub3(bpts[j2]!, apts[j]!)));
      }
      builder.polygon(ids, normal);
    }
  }

  if (!closed && capEnds) {
    const first = rings[0]!;
    const last = rings[n - 1]!;
    const fr0 = frames[0]!;
    const frN = frames[n - 1]!;
    // 截面局部系：right × up = −tangent → 行进方向 tangent = up × right
    const t0 = normalize3(cross3(fr0.up, fr0.right));
    const tN = normalize3(cross3(frN.up, frN.right));
    builder.polygon(first, scale3(t0, -1));
    builder.polygon(last, tN);
  }

  return builder.build({
    materialSlot,
    ...(options.hardEdgeAngleDeg !== undefined ? { hardEdgeAngleDeg: options.hardEdgeAngleDeg } : {}),
  });
}

/** 参数化角翼（翘角）规格：角点位于檐口外沿顶面，along 为沿檐线方向（朝翼尖外延为正）。 */
export interface RoofCornerWingSpec {
  /** 角点（檐口外沿顶面）。 */
  readonly origin: SweepVec3;
  /** 沿檐线方向（水平分量必须非零；翼尖朝 +along 外延）。 */
  readonly along: SweepVec3;
  /** 角内回搭长度（沿 −along，米，默认 0.6）。 */
  readonly backLength?: number;
  /** 翼尖外延长度（沿 +along，米，默认 0.75）。 */
  readonly forwardLength?: number;
  /** 截面宽（横向，米，默认 0.5）。 */
  readonly width?: number;
  /** 截面厚（法向，米，默认 0.1）。 */
  readonly thickness?: number;
  /** 翼尖起翘高度（米，默认 0.35）。 */
  readonly upturn?: number;
  /** 起翘曲线指数（>1 时先平后翘，默认 1.8）。 */
  readonly curvature?: number;
  /** 采样段数（默认 8，至少 2）。 */
  readonly segments?: number;
  readonly materialSlot?: string;
}

/**
 * 参数化角翼：沿檐线水平方向 `along` 从角内 `−backLength` 到翼尖 `+forwardLength` 扫掠矩形截面，
 * 翼尖按 `y = upturn · clamp(s/forwardLength, 0, 1)^curvature` 起翘；产物水密且世界轴包围盒可预测。
 */
export function roofCornerWing(spec: RoofCornerWingSpec): SolidMesh {
  const back = spec.backLength ?? 0.6;
  const forward = spec.forwardLength ?? 0.75;
  const width = spec.width ?? 0.5;
  const thickness = spec.thickness ?? 0.1;
  const upturn = spec.upturn ?? 0.35;
  const curvature = spec.curvature ?? 1.8;
  const segments = spec.segments ?? 8;
  if (!(back >= 0) || !(forward > 0)) throw new Error("roofCornerWing: backLength 须 ≥0 且 forwardLength 须 >0");
  if (!(width > 0) || !(thickness > 0)) throw new Error("roofCornerWing: width / thickness 须 >0");
  if (!(upturn >= 0)) throw new Error("roofCornerWing: upturn 须 ≥0");
  if (!(curvature > 0)) throw new Error("roofCornerWing: curvature 须 >0");
  if (!Number.isInteger(segments) || segments < 2) throw new Error("roofCornerWing: segments 须为 ≥2 的整数");
  const along = normalize3([spec.along[0], 0, spec.along[2]]);
  if (len3(along) <= EPS) throw new Error("roofCornerWing: along 的水平分量不能为零");

  const total = back + forward;
  const path: SweepVec3[] = [];
  for (let i = 0; i <= segments; i += 1) {
    const s = -back + (total * i) / segments;
    const u = Math.min(1, Math.max(0, s / forward));
    const rise = upturn * Math.pow(u, curvature);
    path.push([
      spec.origin[0] + along[0] * s,
      spec.origin[1] + thickness / 2 + rise,
      spec.origin[2] + along[2] * s,
    ]);
  }
  return roofSweep(path, {
    profile: roofSweepRectProfile(width, thickness, spec.materialSlot),
    capEnds: true,
    ...(spec.materialSlot !== undefined ? { materialSlot: spec.materialSlot } : {}),
  });
}
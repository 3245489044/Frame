/**
 * 内容道具：faceCage（脸部规范四边控制笼）。
 *
 * 对应脸部方案 §3.2 / §4.1 的 `FaceCage` 原语：不直接产出最终雕刻网格，而是产出一张
 * **语义连续的四边笼** —— 环向 cols 列 × 纵向 rows 行，眼裂与口裂是笼上真实挖掉的四边形窗口，
 * 边界顶点按 landmark 塑成杏仁眼裂与唇裂；其余顶点由「头型站表 + 五官雕刻场」决定。
 *
 * 关键点：
 * - 控制笼约 1.2k quads，经节点 `ops.subdiv {cage:"polygon", levels:2}` → ~40k tri；
 *   与旧 `paramGrid` 头壳（95k tri）+ 独立眼睑补片/嘴壳相比，脸部预算下降一半以上。
 * - 眼睛/嘴唇/鼻子/下巴是**同一张面**：眼睑缘是眼洞的边界环，唇红缘是口洞边界与其外一圈支撑行。
 * - 输出 `userData.surfaceMesh.faces` 供 `subdivideGeometry(cage:"polygon")` 按真四边笼读；
 *   `userData.faceCage` 记录笼统计与挖孔位置，供审计/调试读取。
 * - 参数全部来自配方：头型站表、landmark（眼/口/鼻/眉/颊/下巴）与雕刻强度；
 *   框架不写任何角色 id 分支，换比例只改参数。
 */

import * as THREE from "three";
import type { PropBuilder } from "scene-framework-three";
import { declareSurfaceFaces } from "../../bake/topology/surfaceMesh.js";
import type { PropBuilderEntry, PropEmit } from "./shared.js";

type Knot = readonly [number, number];
type Vec3 = readonly [number, number, number];

interface SectionStation {
  readonly y: number;
  readonly cz: number;
  readonly rx: number;
  readonly rz: number;
}

interface HarmonicSpec {
  readonly k: number;
  readonly ampX: number | readonly Knot[];
  readonly ampZ: number | readonly Knot[];
  readonly phaseDeg: number;
}

interface EyeLandmark {
  readonly x: number;
  readonly y: number;
  readonly halfWidth: number;
  readonly halfHeight: number;
  readonly tilt: number;
  readonly gap: number;
}

interface BrowLandmark {
  readonly y: number;
  readonly ridge: number;
}

interface MouthLandmark {
  readonly y: number;
  readonly halfWidth: number;
  /** 口裂中心半高（米）：笼行距另算，边界顶点会收到 ±slit。 */
  readonly slit: number;
  readonly cornerLift: number;
  /** 默认笼行在嘴裂上下的展开量（米），用于布置唇红缘支撑行。 */
  readonly rowSpread: number;
}

interface NoseLandmark {
  readonly tipY: number;
  readonly baseY: number;
  readonly width: number;
  readonly projection: number;
}

interface FaceLandmarks {
  readonly eye: EyeLandmark;
  readonly brow: BrowLandmark;
  readonly mouth: MouthLandmark;
  readonly nose: NoseLandmark;
  readonly cheek: { readonly y: number; readonly fullness: number };
  readonly chin: { readonly y: number; readonly fullness: number };
}

interface SculptSpec {
  socket: number;
  brow: number;
  lidFold: number;
  lidBag: number;
  cheekbone: number;
  cheek: number;
  temple: number;
  noseBridge: number;
  noseTip: number;
  ala: number;
  nostril: number;
  philtrum: number;
  lipUpper: number;
  lipLower: number;
  mouthCorner: number;
  chinCleft: number;
  chin: number;
  jaw: number;
}

interface TintRegion {
  /** 目标线性色（与 m_skin baseColor 同空间）；生成器算出 COLOR_0 乘数 = 目标/基色。 */
  readonly color: readonly [number, number, number];
  /** 0..1 区域强度（乘在区域权重上）。 */
  readonly strength: number;
}

interface FaceTintSpec {
  /** 皮肤基色（用于把目标色换算为 COLOR_0 乘数）。 */
  readonly base: readonly [number, number, number];
  readonly lips?: TintRegion;
  readonly cheek?: TintRegion;
  readonly eyeSocket?: TintRegion;
}

interface FaceCageSpec {
  readonly profile: readonly SectionStation[];
  readonly power: number | readonly Knot[];
  readonly harmonics: readonly HarmonicSpec[];
  readonly columns: number;
  readonly landmarks: FaceLandmarks;
  readonly sculpt: SculptSpec;
  readonly expressions: Readonly<Record<string, number>>;
  readonly tint: FaceTintSpec | null;
}

/** 脸部表情相对 morph target 的规范名（15 个；对应 P2 的 12–16 个基础 target）。 */
export const FACE_EXPRESSION_NAMES = [
  "blinkL", "blinkR", "squintL", "squintR",
  "browUpL", "browUpR", "browDownL", "browDownR",
  "jawOpen", "smileL", "smileR", "mouthWide", "mouthPucker", "noseSneer", "cheekPuff",
] as const;
export type FaceExpressionName = (typeof FACE_EXPRESSION_NAMES)[number];

const DEFAULT_EXPRESSIONS: Readonly<Record<string, number>> = Object.fromEntries(
  FACE_EXPRESSION_NAMES.map((name) => [name, 1]),
);

const DEFAULT_SCULPT: SculptSpec = {
  socket: 0.0032,
  brow: 0.0026,
  lidFold: 0.0018,
  lidBag: 0.0012,
  cheekbone: 0.0022,
  cheek: 0.0028,
  temple: 0.0012,
  noseBridge: 0.0022,
  noseTip: 0.0088,
  ala: 0.0028,
  nostril: 0.0015,
  philtrum: 0.0010,
  lipUpper: 0.0024,
  lipLower: 0.0030,
  mouthCorner: 0.0010,
  chinCleft: 0.0013,
  chin: 0.0021,
  jaw: 0.0014,
};

function num(value: unknown, label: string, fallback?: number): number {
  if (value === undefined && fallback !== undefined) return fallback;
  if (typeof value !== "number" || !Number.isFinite(value)) throw new Error(`faceCage: ${label} 必须是有限数字`);
  return value;
}

function vec(value: unknown, label: string, length: number): number[] {
  if (!Array.isArray(value) || value.length < length) throw new Error(`faceCage: ${label} 必须是长度 ${length} 的数组`);
  return Array.from({ length }, (_, index) => num(value[index], `${label}[${index}]`));
}

function readProfile(raw: unknown): SectionStation[] {
  if (!Array.isArray(raw) || raw.length < 3) throw new Error("faceCage: profile 至少需要 3 个站位 [y,cz,rx,rz]");
  const stations = raw.map((item, index) => {
    if (Array.isArray(item)) {
      const [y, cz, rx, rz] = vec(item, `profile[${index}]`, 4);
      if (!(rx! > 0 && rz! > 0)) throw new Error(`faceCage: profile[${index}] 的 rx/rz 必须为正`);
      return { y: y!, cz: cz!, rx: rx!, rz: rz! };
    }
    if (item && typeof item === "object") {
      const row = item as Record<string, unknown>;
      const y = num(row["y"], `profile[${index}].y`);
      const cz = num(row["cz"], `profile[${index}].cz`);
      const rx = num(row["rx"], `profile[${index}].rx`);
      const rz = num(row["rz"], `profile[${index}].rz`);
      if (!(rx > 0 && rz > 0)) throw new Error(`faceCage: profile[${index}] 的 rx/rz 必须为正`);
      return { y, cz, rx, rz };
    }
    throw new Error(`faceCage: profile[${index}] 必须是 [y,cz,rx,rz] 或 {y,cz,rx,rz}`);
  });
  stations.sort((a, b) => a.y - b.y);
  for (let i = 1; i < stations.length; i += 1) {
    if (!(stations[i]!.y > stations[i - 1]!.y + 1e-6)) throw new Error("faceCage: profile 的 y 必须严格递增");
  }
  return stations;
}

function readKnots(raw: unknown, label: string): readonly Knot[] | null {
  if (!Array.isArray(raw) || raw.length === 0) return null;
  const knots = raw.map((item, index) => {
    if (Array.isArray(item) && item.length >= 2) {
      return [num(item[0], `${label}[${index}][0]`), num(item[1], `${label}[${index}][1]`)] as const;
    }
    if (item && typeof item === "object") {
      const row = item as Record<string, unknown>;
      return [num(row["t"] ?? row["x"], `${label}[${index}].t`), num(row["v"] ?? row["y"], `${label}[${index}].v`)] as const;
    }
    throw new Error(`faceCage: ${label}[${index}] 必须是 [t,v] 或 {t,v}`);
  });
  knots.sort((a, b) => a[0] - b[0]);
  return knots;
}

function readHarmonics(raw: unknown): HarmonicSpec[] {
  if (raw === undefined) return [];
  if (!Array.isArray(raw)) throw new Error("faceCage: harmonics 必须是数组");
  return raw.map((item, index) => {
    if (Array.isArray(item) && item.length >= 4) {
      // 兼容生成器 HEAD_SECTION 的四元组：[k, ampX, ampZ, phaseDeg]
      const k = num(item[0], `harmonics[${index}].k`);
      const rawX = Array.isArray(item[1]) ? (item[1] as readonly Knot[]) : num(item[1], `harmonics[${index}].ampX`);
      const rawZ = Array.isArray(item[2]) ? (item[2] as readonly Knot[]) : num(item[2], `harmonics[${index}].ampZ`);
      return { k, ampX: parseAmp(rawX, `harmonics[${index}].ampX`), ampZ: parseAmp(rawZ, `harmonics[${index}].ampZ`), phaseDeg: num(item[3], `harmonics[${index}].phaseDeg`) };
    }
    if (item && typeof item === "object") {
      const row = item as Record<string, unknown>;
      return {
        k: num(row["k"], `harmonics[${index}].k`),
        ampX: parseAmp(row["ampX"], `harmonics[${index}].ampX`),
        ampZ: parseAmp(row["ampZ"], `harmonics[${index}].ampZ`),
        phaseDeg: num(row["phaseDeg"], `harmonics[${index}].phaseDeg`, 0),
      };
    }
    throw new Error(`faceCage: harmonics[${index}] 必须是 [k,ampX,ampZ,phaseDeg] 或 {k,ampX,ampZ,phaseDeg}`);
  });
}

function parseAmp(raw: unknown, label: string): number | readonly Knot[] {
  if (typeof raw === "number") return num(raw, label);
  const knots = readKnots(raw, label);
  if (!knots) throw new Error(`faceCage: ${label} 不能为空`);
  return knots;
}

function readLandmarks(raw: unknown): FaceLandmarks {
  if (!raw || typeof raw !== "object") throw new Error("faceCage: landmarks 不能为空");
  const row = raw as Record<string, unknown>;
  const eyeRow = (row["eye"] ?? {}) as Record<string, unknown>;
  const browRow = (row["brow"] ?? {}) as Record<string, unknown>;
  const mouthRow = (row["mouth"] ?? {}) as Record<string, unknown>;
  const noseRow = (row["nose"] ?? {}) as Record<string, unknown>;
  const cheekRow = (row["cheek"] ?? {}) as Record<string, unknown>;
  const chinRow = (row["chin"] ?? {}) as Record<string, unknown>;
  const eye: EyeLandmark = {
    x: num(eyeRow["x"], "landmarks.eye.x"),
    y: num(eyeRow["y"], "landmarks.eye.y"),
    halfWidth: num(eyeRow["halfWidth"], "landmarks.eye.halfWidth"),
    halfHeight: num(eyeRow["halfHeight"], "landmarks.eye.halfHeight"),
    tilt: num(eyeRow["tilt"], "landmarks.eye.tilt", 0.0012),
    gap: num(eyeRow["gap"], "landmarks.eye.gap", 0.0006),
  };
  if (!(eye.x > 0 && eye.halfWidth > 0 && eye.halfHeight > 0)) throw new Error("faceCage: landmarks.eye 尺寸必须为正");
  if (eye.x - eye.halfWidth < 0) throw new Error("faceCage: landmarks.eye 内眼角越过中线");
  const brow: BrowLandmark = {
    y: num(browRow["y"], "landmarks.brow.y", eye.y + eye.halfHeight * 1.85),
    ridge: num(browRow["ridge"], "landmarks.brow.ridge", 1),
  };
  const mouth: MouthLandmark = {
    y: num(mouthRow["y"], "landmarks.mouth.y"),
    halfWidth: num(mouthRow["halfWidth"], "landmarks.mouth.halfWidth"),
    slit: num(mouthRow["slit"], "landmarks.mouth.slit", 0.0011),
    cornerLift: num(mouthRow["cornerLift"], "landmarks.mouth.cornerLift", 0.0011),
    rowSpread: num(mouthRow["rowSpread"], "landmarks.mouth.rowSpread", 0.006),
  };
  if (!(mouth.halfWidth > 0 && mouth.rowSpread > 0.002)) throw new Error("faceCage: landmarks.mouth 尺寸非法");
  const nose: NoseLandmark = {
    tipY: num(noseRow["tipY"], "landmarks.nose.tipY"),
    baseY: num(noseRow["baseY"], "landmarks.nose.baseY"),
    width: num(noseRow["width"], "landmarks.nose.width"),
    projection: num(noseRow["projection"], "landmarks.nose.projection", 1),
  };
  if (!(nose.tipY > nose.baseY && nose.width > 0)) throw new Error("faceCage: landmarks.nose 需满足 tipY > baseY 且 width > 0");
  return {
    eye,
    brow,
    mouth,
    nose,
    cheek: {
      y: num(cheekRow["y"], "landmarks.cheek.y", mouth.y + 0.016),
      fullness: num(cheekRow["fullness"], "landmarks.cheek.fullness", 1),
    },
    chin: {
      y: num(chinRow["y"], "landmarks.chin.y", mouth.y - 0.024),
      fullness: num(chinRow["fullness"], "landmarks.chin.fullness", 1),
    },
  };
}

function readSculpt(raw: unknown): SculptSpec {
  if (raw === undefined) return DEFAULT_SCULPT;
  if (!raw || typeof raw !== "object") throw new Error("faceCage: sculpt 必须是对象");
  const row = raw as Record<string, unknown>;
  const out = { ...DEFAULT_SCULPT } as Record<keyof SculptSpec, number>;
  for (const key of Object.keys(DEFAULT_SCULPT) as (keyof SculptSpec)[]) {
    out[key] = num(row[key], `sculpt.${key}`, DEFAULT_SCULPT[key]);
  }
  return out;
}

// ─── 曲线求值 ──────────────────────────────────────────────

function catmullEval(knots: readonly Knot[], t: number): number {
  if (knots.length === 1) return knots[0]![1];
  if (t <= knots[0]![0]) return knots[0]![1];
  const last = knots[knots.length - 1]!;
  if (t >= last[0]) return last[1];
  let segment = 0;
  while (segment < knots.length - 2 && t > knots[segment + 1]![0]) segment += 1;
  const at = (i: number): Knot => knots[Math.max(0, Math.min(knots.length - 1, i))]!;
  const p0 = at(segment - 1);
  const p1 = knots[segment]!;
  const p2 = knots[segment + 1]!;
  const p3 = at(segment + 2);
  const u = (t - p1[0]) / ((p2[0] - p1[0]) || 1);
  const u2 = u * u;
  const u3 = u2 * u;
  return 0.5 * (
    2 * p1[1]
    + (-p0[1] + p2[1]) * u
    + (2 * p0[1] - 5 * p1[1] + 4 * p2[1] - p3[1]) * u2
    + (-p0[1] + 3 * p1[1] - 3 * p2[1] + p3[1]) * u3
  );
}

/**
 * 自然三次样条（二阶导端点取 0）——与角色工具侧 `headSurface.naturalSpline` 同一口径。
 *
 * 为什么不用分段 Hermite：旧 `evalStations` 逐段给切线（p0→p2、p1→p3）只保证 C1，
 * 二阶导在站表高度处跳变；头壳明暗由法线（一阶导）决定，曲率跳变会在整圈脸上留下一条
 * 横向 Mach 带（s97 下巴特写里的几道横纹，行加密也抹不掉）。改 C2 后整张脸曲率连续，
 * FaceCage 与生成器 `headPointAt` 也回到同一条剖面曲线，不再各算各的。
 */
function naturalSpline(xs: readonly number[], ys: readonly number[]): (x: number) => number {
  const n = xs.length;
  const h = new Array<number>(n - 1);
  for (let i = 0; i < n - 1; i += 1) h[i] = xs[i + 1]! - xs[i]!;
  const c = new Array<number>(n).fill(0);
  const b = new Array<number>(n).fill(0);
  const d = new Array<number>(n).fill(0);
  const alpha = new Array<number>(n).fill(0);
  const l = new Array<number>(n).fill(1);
  const mu = new Array<number>(n).fill(0);
  const z = new Array<number>(n).fill(0);
  for (let i = 1; i < n - 1; i += 1) {
    alpha[i] = (3 * (ys[i + 1]! - ys[i]!)) / h[i]! - (3 * (ys[i]! - ys[i - 1]!)) / h[i - 1]!;
  }
  for (let i = 1; i < n - 1; i += 1) {
    l[i] = 2 * (xs[i + 1]! - xs[i - 1]!) - h[i - 1]! * mu[i - 1]!;
    mu[i] = h[i]! / l[i]!;
    z[i] = (alpha[i]! - h[i - 1]! * z[i - 1]!) / l[i]!;
  }
  for (let j = n - 2; j >= 0; j -= 1) {
    c[j] = z[j]! - mu[j]! * c[j + 1]!;
    b[j] = (ys[j + 1]! - ys[j]!) / h[j]! - (h[j]! * (c[j + 1]! + 2 * c[j]!)) / 3;
    d[j] = (c[j + 1]! - c[j]!) / (3 * h[j]!);
  }
  return (x: number): number => {
    let i = 0;
    while (i < n - 2 && x > xs[i + 1]!) i += 1;
    const dx = x - xs[i]!;
    return ys[i]! + b[i]! * dx + c[i]! * dx * dx + d[i]! * dx * dx * dx;
  };
}

interface SectionSampler {
  readonly yMin: number;
  readonly yMax: number;
  at(y: number): SectionStation;
}

function buildSectionSampler(stations: readonly SectionStation[]): SectionSampler {
  const sorted = [...stations].sort((a, b) => a.y - b.y);
  const ys = sorted.map((row) => row.y);
  const cz = naturalSpline(ys, sorted.map((row) => row.cz));
  const rx = naturalSpline(ys, sorted.map((row) => row.rx));
  const rz = naturalSpline(ys, sorted.map((row) => row.rz));
  const yMin = ys[0]!;
  const yMax = ys[ys.length - 1]!;
  return {
    yMin,
    yMax,
    at(y: number): SectionStation {
      const clamped = Math.max(yMin, Math.min(yMax, y));
      return { y: clamped, cz: cz(clamped), rx: Math.max(0.002, rx(clamped)), rz: Math.max(0.002, rz(clamped)) };
    },
  };
}

const ampSplineCache = new WeakMap<readonly Knot[], (t: number) => number>();
function ampAt(amp: number | readonly Knot[], t: number): number {
  // 振幅/幂次节点表必须按 t 做 C2 插值：旧 catmullEval 是「等距 u」的 Catmull-Rom，
  // 节点间距不等时在 t 参数下一阶导会跳变（如 harmonic2 的 0.1→0.25→0.46 节点），
  // 在整圈头部（含两颊/后脑）留下横向 Mach 带。自然样条与剖面站表同口径。
  if (typeof amp === "number") return amp;
  if (amp.length === 0) return 0;
  if (amp.length === 1) return amp[0]![1];
  let fn = ampSplineCache.get(amp);
  if (!fn) {
    fn = naturalSpline(amp.map((k) => k[0]), amp.map((k) => k[1]));
    ampSplineCache.set(amp, fn);
  }
  const clamped = Math.max(amp[0]![0], Math.min(amp[amp.length - 1]![0], t));
  return fn(clamped);
}

function smoothstep(edge0: number, edge1: number, x: number): number {
  const t = Math.max(0, Math.min(1, (x - edge0) / (edge1 - edge0 || 1)));
  return t * t * (3 - 2 * t);
}

// ─── 脸部笼构造 ────────────────────────────────────────────

interface RowSpec {
  readonly y: number;
  readonly tag?: string;
}

interface HoleSpec {
  readonly rowStart: number;
  readonly rowEnd: number;
  readonly colStart: number;
  readonly colEnd: number;
}

function buildRowSpecs(spec: FaceCageSpec, yMin: number, yMax: number): RowSpec[] {
  const { eye, mouth, nose, brow } = spec.landmarks;
  const eyeTop = eye.y + eye.halfHeight;
  const eyeBot = eye.y - eye.halfHeight;
  const browSupportY = Math.max(brow.y, eyeTop + eye.halfHeight * 0.9);
  const lidCreaseY = eyeTop + eye.halfHeight * 0.48;
  // 口裂边界行只做「薄薄一层」，真正撑起唇红缘的是其外侧 2 mm 的 lipUpper/lipLower 支撑行。
  const mouthTop = mouth.y + Math.min(mouth.rowSpread * 0.28, 0.0018);
  const mouthBot = mouth.y - Math.min(mouth.rowSpread * 0.28, 0.0018);
  const lipUpperY = mouth.y + Math.min(mouth.rowSpread * 0.65, 0.0042);
  const lipLowerY = mouth.y - Math.min(mouth.rowSpread * 0.65, 0.0042);
  const lipLowerOuterY = lipLowerY - mouth.rowSpread * 0.75;
  const chinY = spec.landmarks.chin.y;
  // 颏唇沟必须落在「下唇外缘 → 颏点」之间；旧式 Math.max 会把沟顶到几乎贴住下唇外缘（0.3 mm 双行），
  // 细分后读成一条水平拼缝。这里按 35% 比例放在沟的解剖位置（靠近下唇外缘）。
  const chinCleftY = lipLowerOuterY > chinY
    ? lipLowerOuterY + (chinY - lipLowerOuterY) * 0.35
    : (lipLowerOuterY + chinY) / 2;
  const topSpan = yMax - browSupportY;
  const rows: RowSpec[] = [
    { y: yMax },
    { y: yMax - topSpan * 0.22 },
    { y: yMax - topSpan * 0.45 },
    { y: yMax - topSpan * 0.68 },
    { y: yMax - topSpan * 0.86 },
    { y: browSupportY, tag: "brow" },
    { y: lidCreaseY },
    { y: eyeTop, tag: "eyeTop" },
    { y: eye.y, tag: "eyeMid" },
    { y: eyeBot, tag: "eyeBot" },
    { y: eyeBot - eye.halfHeight * 0.46, tag: "lidLower" },
    { y: Math.min(eyeBot - eye.halfHeight * 0.95, nose.tipY + (eyeBot - nose.tipY) * 0.38) },
    { y: nose.tipY, tag: "noseTip" },
    { y: (nose.tipY + nose.baseY) / 2, tag: "noseMid" },
    { y: nose.baseY, tag: "noseBase" },
    { y: Math.max(nose.baseY - 0.0005, (nose.baseY + lipUpperY) / 2), tag: "philtrum" },
    { y: lipUpperY, tag: "lipUpper" },
    { y: mouthTop, tag: "mouthTop" },
    { y: mouthBot, tag: "mouthBot" },
    { y: lipLowerY, tag: "lipLower" },
    { y: lipLowerOuterY, tag: "lipLowerOuter" },
    { y: chinCleftY, tag: "chinCleft" },
    { y: chinY, tag: "chin" },
    { y: yMin },
  ];
  // 防重复行（拓扑必须严格降序）：太近时优先保留带 tag 的特征行。
  const out: RowSpec[] = [];
  for (const row of rows) {
    const prev = out[out.length - 1];
    if (!prev) {
      out.push(row);
      continue;
    }
    if (row.y < prev.y - 1e-4) {
      out.push(row);
    } else if (row.tag && !prev.tag) {
      out[out.length - 1] = { ...row, y: Math.min(row.y, prev.y - 1e-4) };
    }
  }
  // 可见脸部（眉弓以下至颏底）行距均匀加密。
  // CC 2 级细分的极限面局部支撑只跨 ±1 个笼行：笼行距 5–17 mm 时，相邻笼行之间近似直纹面，
  // 曲率集中在笼行上，法线在此突转 → 整圈水平 Mach 带（s97 下唇/鼻底/颧下横带；s104 关掉雕刻/谐波后仍复现）。
  // 旧实现只加密下巴，鼻底—颧—眼下的 4.5/13/17 mm 大跨距仍是折带源。这里从眉弓支撑行到 yMin
  // 统一按 maxGap 插纯支撑行（带 tag 的特征行全部保留，不加雕刻覆盖）。
  // 全头（含颅顶）统一行距：若只在眉弓以下加密，眉弓行上方 ~10mm / 下方 3mm 的行距突会变让 CC 极限面法线转折，同样形成整圈横带。
  const faceStart = 0;
  const maxGap = 0.0030;
  const refined = out.slice(0, faceStart + 1);
  for (let i = faceStart; i < out.length - 1; i += 1) {
    const upper = out[i]!;
    const lower = out[i + 1]!;
    const gap = upper.y - lower.y;
    // 孔区间也按同一 maxGap 插支撑行，保持整张笼行距均匀（眼/口孔内插行后的孔缘由 vertexOf 的
    // 孔缘插值覆盖保证是干净的眼裂/口裂曲线）。若跳过孔区，行距会在 eyeTop/eyeBot 处从 3mm 突变到 9mm，
    // CC 极限面在该行产生法线折转 → 整圈横带（s106 实测）。
    const pieces = Math.max(1, Math.ceil(gap / maxGap));
    for (let k = 1; k <= pieces; k += 1) {
      if (k === pieces) refined.push(lower);
      else refined.push({ y: upper.y + ((lower.y - upper.y) * k) / pieces });
    }
  }
  return refined;
}

function buildFaceCage(spec: FaceCageSpec): THREE.BufferGeometry {
  const profile = spec.profile;
  const yMin = profile[0]!.y;
  const yMax = profile[profile.length - 1]!.y;
  const sectionAt = buildSectionSampler(profile).at;
  const lm = spec.landmarks;
  const sc = spec.sculpt;
  const cols = spec.columns;
  const stepDeg = 360 / cols;
  const rows = buildRowSpecs(spec, yMin, yMax);
  const rowIndex = (tag: string): number => {
    const found = rows.findIndex((row) => row.tag === tag);
    if (found < 0) throw new Error(`faceCage: 缺少特征行 ${tag}`);
    return found;
  };
  const iEyeTop = rowIndex("eyeTop");
  const iEyeBot = rowIndex("eyeBot");
  const iMouthTop = rowIndex("mouthTop");
  const iMouthBot = rowIndex("mouthBot");
  const iLidLower = rowIndex("lidLower");
  const iLipUpper = rowIndex("lipUpper");
  const iLipLower = rowIndex("lipLower");
  const iLipLowerOuter = rowIndex("lipLowerOuter");
  const iChin = rowIndex("chin");
  const iBrow = rowIndex("brow");

  const tOfY = (y: number): number => Math.max(0, Math.min(1, (y - yMin) / (yMax - yMin)));

  const base = (y: number, phiDeg: number): Vec3 => {
    const section = sectionAt(y);
    const t = tOfY(y);
    const power = ampAt(spec.power, t);
    const phi = (phiDeg * Math.PI) / 180;
    const c = Math.cos(phi);
    const s = Math.sin(phi);
    const u = Math.sign(c) * Math.abs(c) ** (2 / Math.max(1.2, power));
    const v = Math.sign(s) * Math.abs(s) ** (2 / Math.max(1.2, power));
    let widthScale = 1;
    let depthScale = 1;
    for (const harmonic of spec.harmonics) {
      const wave = Math.cos(harmonic.k * (phi - (harmonic.phaseDeg * Math.PI) / 180));
      widthScale += ampAt(harmonic.ampX, t) * wave;
      depthScale += ampAt(harmonic.ampZ, t) * wave;
    }
    return [section.rx * u * widthScale, y, section.cz + section.rz * v * depthScale];
  };

  const sub = (a: Vec3, b: Vec3): Vec3 => [a[0] - b[0], a[1] - b[1], a[2] - b[2]];
  const add = (a: Vec3, b: Vec3, k = 1): Vec3 => [a[0] + b[0] * k, a[1] + b[1] * k, a[2] + b[2] * k];
  const cross = (a: Vec3, b: Vec3): Vec3 => [
    a[1] * b[2] - a[2] * b[1],
    a[2] * b[0] - a[0] * b[2],
    a[0] * b[1] - a[1] * b[0],
  ];
  const normalize = (a: Vec3): Vec3 => {
    const length = Math.hypot(a[0], a[1], a[2]) || 1;
    return [a[0] / length, a[1] / length, a[2] / length];
  };

  const normalAt = (y: number, phiDeg: number): Vec3 => {
    const dy = 0.0008;
    const dphi = 0.6;
    const py = sub(base(Math.min(yMax, y + dy), phiDeg), base(Math.max(yMin, y - dy), phiDeg));
    const pp = sub(base(y, phiDeg + dphi), base(y, phiDeg - dphi));
    let n = normalize(cross(py, pp));
    const p = base(y, phiDeg);
    const section = sectionAt(y);
    const radial: Vec3 = [p[0], 0, p[2] - section.cz];
    if (n[0] * radial[0] + n[2] * radial[2] < 0) n = [-n[0], -n[1], -n[2]];
    return n;
  };

  const angleForX = (y: number, xTarget: number): number => {
    let lo = 0;
    let hi = 90;
    for (let i = 0; i < 48; i += 1) {
      const mid = (lo + hi) / 2;
      if (base(y, mid)[0] > xTarget) lo = mid;
      else hi = mid;
    }
    return (lo + hi) / 2;
  };

  const colForAngle = (deg: number): number => {
    const raw = Math.round(deg / stepDeg);
    return Math.max(0, Math.min(cols, raw));
  };

  const eyeColOuter = colForAngle(angleForX(lm.eye.y, lm.eye.x + lm.eye.halfWidth));
  const eyeColInner = colForAngle(angleForX(lm.eye.y, Math.max(0.0005, lm.eye.x - lm.eye.halfWidth)));
  const eyeColsA = Math.min(eyeColOuter, eyeColInner);
  const eyeColsB = Math.max(eyeColOuter, eyeColInner);
  if (!(eyeColsB - eyeColsA >= 3)) throw new Error("faceCage: 眼睛在环向格上过窄（至少需要 3 格），请增加 columns 或 eye.halfWidth");
  const mirrorCol = (j: number): number => cols / 2 - j;
  const eyeColsLeftA = mirrorCol(eyeColsB);
  const eyeColsLeftB = mirrorCol(eyeColsA);

  const mouthCol = colForAngle(angleForX(lm.mouth.y, lm.mouth.halfWidth));
  const mouthColNear = Math.min(mouthCol, cols / 2 - 1);
  const mouthColA = mouthColNear;
  const mouthColB = mirrorCol(mouthColNear);
  if (!(mouthColB - mouthColA >= 2)) throw new Error("faceCage: 嘴在环向格上过窄（至少需要 2 格）");

  const holes: HoleSpec[] = [
    { rowStart: iEyeTop, rowEnd: iEyeBot, colStart: eyeColsA, colEnd: eyeColsB },
    { rowStart: iEyeTop, rowEnd: iEyeBot, colStart: eyeColsLeftA, colEnd: eyeColsLeftB },
    { rowStart: iMouthTop, rowEnd: iMouthBot, colStart: mouthColA, colEnd: mouthColB },
  ];
  const inHole = (i: number, j: number): boolean => {
    for (const hole of holes) {
      if (i >= hole.rowStart && i < hole.rowEnd && j >= hole.colStart && j < hole.colEnd) return true;
    }
    return false;
  };

  const gauss = (value: number, center: number, sigma: number): number =>
    Math.exp(-(((value - center) / sigma) ** 2));

  /**
   * 五官雕刻场：返回沿法线的位移（米）。全部对称；眼睛/嘴的孔边界另由 row/col 覆盖。
   * 这是一个「形状函数」而不是贴片：没有第二个几何壳，所有特征都来自同一张控制笼。
   */
  const sculptAt = (y: number, phiDeg: number, point: Vec3): number => {
    const x = point[0];
    const ax = Math.abs(x);
    const eye = lm.eye;
    const eyeTop = eye.y + eye.halfHeight;
    const eyeBot = eye.y - eye.halfHeight;
    let d = 0;

    // 眼眶：眼周椭圆凹陷（只有这一个负向场，让眼睑有地方包住眼球）
    const ex = (ax - eye.x) / (eye.halfWidth * 1.22);
    const ey = (y - eye.y) / (eye.halfHeight * 1.95);
    d -= sc.socket * Math.exp(-(ex * ex + ey * ey) * 0.95);

    // 眉弓
    d += sc.brow * lm.brow.ridge
      * gauss(ax, eye.x * 1.04, eye.halfWidth * 1.38)
      * gauss(y, lm.brow.y, eye.halfHeight * 0.95)
      * 0.85;

    // 上睑褶皱：先设一条浅沟（双眼皮折痕），再在上方托起眉下软组织。
    const upperFoldY = eyeTop + eye.halfHeight * 0.52;
    const creaseY = eyeTop + eye.halfHeight * 0.28;
    d -= sc.lidFold * 0.55
      * gauss(ax, eye.x, eye.halfWidth * 1.08)
      * gauss(y, creaseY, eye.halfHeight * 0.17);
    d += sc.lidFold
      * gauss(ax, eye.x, eye.halfWidth * 1.14)
      * gauss(y, upperFoldY, eye.halfHeight * 0.34);

    // 下睑/卧蚕
    d += sc.lidBag
      * gauss(ax, eye.x, eye.halfWidth * 1.15)
      * gauss(y, eyeBot - eye.halfHeight * 0.42, eye.halfHeight * 0.55);

    // 颧骨、面颊、太阳穴
    d += sc.cheekbone * gauss(ax, eye.x * 1.28, 0.022) * gauss(y, eyeBot - eye.halfHeight * 0.7, 0.017);
    d += sc.cheek * lm.cheek.fullness * gauss(ax, eye.x * 1.35, 0.025) * gauss(y, lm.cheek.y, 0.021);
    d -= sc.temple * gauss(ax, eye.x * 1.95, 0.016) * gauss(y, eyeTop + eye.halfHeight * 1.8, 0.022);

    // 鼻：鼻背脊、鼻尖、鼻翼、鼻孔沟
    const nose = lm.nose;
    const bridgeY = (eyeBot + nose.tipY) / 2;
    d += sc.noseBridge * nose.projection
      * gauss(x, 0, Math.max(0.004, nose.width * 0.52))
      * gauss(y, bridgeY, Math.abs(eyeBot - nose.tipY) * 0.72)
      * 0.9;
    d += sc.noseTip * nose.projection
      * gauss(x, 0, nose.width * 0.66)
      * gauss(y, nose.tipY, 0.0068);
    const alaY = nose.baseY + (nose.tipY - nose.baseY) * 0.35;
    d += sc.ala * nose.projection
      * gauss(ax, nose.width * 0.64, nose.width * 0.34)
      * gauss(y, alaY, 0.0042);
    d -= sc.nostril * nose.projection
      * gauss(ax, nose.width * 0.42, nose.width * 0.24)
      * gauss(y, nose.baseY + 0.0005, 0.0024);

    // 人中沟
    d -= sc.philtrum * gauss(x, 0, 0.0032) * gauss(y, (nose.baseY + lm.mouth.y) / 2, 0.0052);

    // 唇体（体积；边界行/列另有唇红缘覆盖）
    const mw = lm.mouth.halfWidth;
    const upperShape = 1 - 0.32 * gauss(x, 0, mw * 0.26);
    d += sc.lipUpper * upperShape
      * gauss(x, 0, mw * 0.78)
      * gauss(y, lm.mouth.y + lm.mouth.rowSpread * 0.58, 0.0026);
    d += sc.lipLower
      * gauss(x, 0, mw * 0.74)
      * gauss(y, lm.mouth.y - lm.mouth.rowSpread * 0.58, 0.0031);
    d -= sc.mouthCorner
      * gauss(ax, mw, 0.0026)
      * gauss(y, lm.mouth.y, 0.0032);

    // 下巴、颏唇沟、下颌角
    d += sc.chin * lm.chin.fullness * gauss(x, 0, 0.015) * gauss(y, lm.chin.y, 0.0095);
    d -= sc.chinCleft * gauss(x, 0, 0.012) * gauss(y, lm.chin.y + 0.009, 0.0042);
    // 下颌角体积应落在下颌体（颏点上方 ~10 mm），旧中心 cheek.y−22 mm（≈口裂高度）会在两颊刻出一道水平隆带。
    d += sc.jaw * gauss(ax, eye.x * 1.62, 0.016) * gauss(y, lm.chin.y + 0.010, 0.018);
    return d;
  };

  // 眼/口边界覆盖：返回最终控制点。col 是主网格列号（0..cols-1），side 用于左右镜像。
  const eyeBoundaryPoint = (j: number, top: boolean, side: 1 | -1, leftA: number, leftB: number): Vec3 => {
    const jMin = side > 0 ? eyeColsA : eyeColsLeftA;
    const jMax = side > 0 ? eyeColsB : eyeColsLeftB;
    void leftA;
    void leftB;
    const t = side > 0 ? (j - jMin) / (jMax - jMin) : (jMax - j) / (jMax - jMin);
    const tc = Math.max(0, Math.min(1, t));
    const arc = Math.pow(Math.max(0, Math.sin(Math.PI * tc)), top ? 0.72 : 0.80);
    const baseY = lm.eye.y + lm.eye.tilt * (0.5 - tc);
    const half = top ? lm.eye.halfHeight * 1.02 : lm.eye.halfHeight * 0.90;
    const y = baseY + (top ? 1 : -1) * (lm.eye.gap / 2 + half * arc);
    const phi = j * stepDeg;
    const p = base(y, phi);
    const n = normalAt(y, phi);
    const lift = top ? 0.0007 : 0.0008;
    return add(p, n, lift);
  };

  const mouthBoundaryPoint = (j: number, top: boolean): Vec3 => {
    const center = cols / 4;
    const span = center - mouthColA;
    const t = Math.max(-1, Math.min(1, (j - center) / span));
    const baseY = lm.mouth.y + lm.mouth.cornerLift * t * t;
    const gap = Math.max(0.00055, lm.mouth.slit * 2 * (1 - 0.55 * t * t));
    const y = baseY + (top ? 1 : -1) * gap / 2;
    const phi = j * stepDeg;
    const p = base(y, phi);
    const n = normalAt(y, phi);
    return add(p, n, top ? 0.0007 : 0.0009);
  };

  // 网格顶点：只保留被面引用的顶点（孔内中间行自然退出）。环向列 0 与 cols-1 首尾相接（cols 列闭合环）。
  // 注：当前无贴图，环向 UV 不在此处切缝；若要贴图应把 UV 缝作为 surfaceMesh 的显式 seam 属性处理。
  const gridUsed = new Uint8Array(rows.length * cols);
  const cellFaces: { i: number; j: number }[] = [];
  for (let i = 0; i < rows.length - 1; i += 1) {
    for (let j = 0; j < cols; j += 1) {
      if (inHole(i, j)) continue;
      const jn = (j + 1) % cols;
      cellFaces.push({ i, j });
      gridUsed[i * cols + j] = 1;
      gridUsed[i * cols + jn] = 1;
      gridUsed[(i + 1) * cols + j] = 1;
      gridUsed[(i + 1) * cols + jn] = 1;
    }
  }

  const gridToVertex = new Int32Array(rows.length * cols).fill(-1);
  const positions: number[] = [];
  const uvs: number[] = [];
  const vertexRest: [number, number, number][] = [];
  const gridPoint = (i: number, j: number): Vec3 => {
    const row = rows[i]!;
    const y = row.y;
    const col = j % cols;
    const phi = col * stepDeg;
    const p = base(y, phi);
    const n = normalAt(y, phi);
    let delta = sculptAt(y, phi, p);
    // 支撑行/列上的局部强调：让上睑褶与下睑袋在细分后仍可读
    if (i === iEyeTop - 1 && col >= eyeColsA && col <= eyeColsB) delta += sc.lidFold * 0.35;
    if (col >= eyeColsLeftA && col <= eyeColsLeftB && i === iEyeTop - 1) delta += sc.lidFold * 0.35;
    // 卧蚕局部强调：按眼心高斯衰减（旧版整圈生效 / 矩形全眼宽生效，都会在下睑高度形成硬棱）。
    if (i === iLidLower) {
      const bagEnv = Math.exp(-((((Math.abs(p[0]) - lm.eye.x) / (lm.eye.halfWidth * 0.95)) ** 2)));
      delta += sc.lidBag * 0.55 * bagEnv;
    }
    // 唇红缘支撑行：增强嘴唇的体积，同时不改变中心线
    const inMouthBand = col >= mouthColA - 1 && col <= mouthColB + 1;
    if (inMouthBand && (i === iLipUpper || i === iLipLower || i === iLipLowerOuter)) {
      const x = p[0];
      const env = Math.exp(-((x / (lm.mouth.halfWidth * 0.82)) ** 2));
      if (i === iLipUpper) delta += sc.lipUpper * env * 0.38;
      else if (i === iLipLower) delta += sc.lipLower * env * 0.34;
      else delta += sc.lipLower * env * 0.12;
    }
    if (i === iChin) delta += sc.chin * lm.chin.fullness * 0.35 * Math.exp(-((p[0] / 0.016) ** 2));
    return add(p, n, delta);
  };

  const vertexOf = (i: number, jRaw: number): number => {
    const j = jRaw % cols;
    const col = j;
    const key = i * cols + col;
    let id = gridToVertex[key]!;
    if (id >= 0) return id;
    const row = rows[i]!;
    // 眼角列：孔区间内的中间支撑行直接复用眼角（eyeTop 行角点）顶点，保证贴眼角外侧的格子塌成三角形扇而不是退化四边形。
    if (row.y < rows[iEyeTop]!.y - 1e-9 && row.y > rows[iEyeBot]!.y - 1e-9 && (col === eyeColsA || col === eyeColsB || col === eyeColsLeftA || col === eyeColsLeftB)) return vertexOf(iEyeTop, col);
    // 嘴角列同理：口裂角点上下跨度只有 slit 量级，孔区间内更低的支撑行直接复用角点，贴嘴角的格子塌成三角扇。
    if (row.y < rows[iMouthTop]!.y - 1e-9 && row.y > rows[iMouthBot]!.y + 1e-9 && (col === mouthColA || col === mouthColB)) return vertexOf(iMouthTop, col);
    let point: Vec3;
    const uvU = j / cols;
    // 边界覆盖优先于雕刻场：眼睑缘/唇红缘是控制笼的语义边。
    const isEyeTop = i === iEyeTop;
    const isEyeBot = i === iEyeBot;
    // 孔缘通用化：孔区间内任意一行（眼：eyeTop..eyeBot 之间的支撑行；口：mouthTop..mouthBot 之间）
    // 落在孔列范围内时，顶点都落在「孔顶边界点 ↔ 孔底边界点」的竖直孔缘线上；顶/底行取孔缘曲线。
    // 这样加密笼行后孔壁仍是一条干净曲线，不会出现 s105 的锯齿孔缘。
    const eyeInRows = row.y <= rows[iEyeTop]!.y + 1e-9 && row.y >= rows[iEyeBot]!.y - 1e-9;
    const mouthInRows = row.y <= rows[iMouthTop]!.y + 1e-9 && row.y >= rows[iMouthBot]!.y - 1e-9;
    const edgeLerp = (pTop: Vec3, pBot: Vec3): Vec3 => {
      const s = Math.max(0, Math.min(1, (pTop[1] - row.y) / Math.max(1e-9, pTop[1] - pBot[1])));
      return [pTop[0] + (pBot[0] - pTop[0]) * s, pTop[1] + (pBot[1] - pTop[1]) * s, pTop[2] + (pBot[2] - pTop[2]) * s];
    };
    if (eyeInRows && col >= eyeColsA && col <= eyeColsB) {
      const pTop = eyeBoundaryPoint(col, true, 1, eyeColsA, eyeColsB);
      const pBot = eyeBoundaryPoint(col, false, 1, eyeColsA, eyeColsB);
      point = isEyeTop ? pTop : (isEyeBot ? pBot : edgeLerp(pTop, pBot));
    } else if (eyeInRows && col >= eyeColsLeftA && col <= eyeColsLeftB) {
      const pTop = eyeBoundaryPoint(col, true, -1, eyeColsLeftA, eyeColsLeftB);
      const pBot = eyeBoundaryPoint(col, false, -1, eyeColsLeftA, eyeColsLeftB);
      point = isEyeTop ? pTop : (isEyeBot ? pBot : edgeLerp(pTop, pBot));
    } else if (mouthInRows && col >= mouthColA && col <= mouthColB) {
      const pTop = mouthBoundaryPoint(col, true);
      const pBot = mouthBoundaryPoint(col, false);
      point = i === iMouthTop ? pTop : (i === iMouthBot ? pBot : edgeLerp(pTop, pBot));
    } else {
      point = gridPoint(i, col);
    }
    // 唇红缘支撑行：把行距从名义展开量收到自然嘴型附近（不改变拓扑行数）。
    // 旧实现把整圈列（含脸颊/后脑）都吸到口裂高度，导致口裂上下两行在全头塌成相距 ~1 mm 的双行，
    // 在整张脸（含两侧脸颊）形成一圈横向棱带（s97/s99「下唇下方横贯全脸的折线」根因）。
    // 现在只对嘴角外侧 3 列生效并按距离渐隐，其余列回到名义行高。
    if (i === iMouthTop || i === iMouthBot) {
      const outside = Math.max(mouthColA - col, col - mouthColB, 0);
      const snapWeight = outside === 1 ? 1 : outside === 2 ? 0.55 : outside === 3 ? 0.2 : 0;
      if (!(col >= mouthColA && col <= mouthColB) && snapWeight > 0) {
        const t = Math.max(-1, Math.min(1, (col - cols / 4) / (cols / 4 - mouthColA)));
        const phi = col * stepDeg;
        const baseY = lm.mouth.y + lm.mouth.cornerLift * t * t;
        const gap = Math.max(0.00055, lm.mouth.slit * 2 * (1 - 0.55 * t * t));
        const snappedY = baseY + (i === iMouthTop ? 1 : -1) * gap / 2;
        const y = row.y + (snappedY - row.y) * snapWeight;
        const p = base(y, phi);
        const n = normalAt(y, phi);
        point = add(p, n, (sculptAt(y, phi, p) * 0.8 + (i === iMouthTop ? 0.0010 : 0.0015)) * snapWeight);
      }
    }
    point = [point[0], point[1], point[2]];
    id = positions.length / 3;
    gridToVertex[key] = id;
    positions.push(point[0], point[1], point[2]);
    uvs.push(uvU, tOfY(row.y));
    vertexRest.push([point[0], point[1], point[2]]);
    return id;
  };

  const faces: number[][] = [];
  const indices: number[] = [];
  for (const { i, j } of cellFaces) {
    const a = vertexOf(i, j);
    const b = vertexOf(i + 1, j);
    const c = vertexOf(i + 1, j + 1);
    const d = vertexOf(i, j + 1);
    // 行序是「上→下」（y 递减）：反序绕法是 [a, d, c, b]。
    // 眼裂孔两端的眼角（eyeColsA / eyeColsB 列）在孔区间内上下孔缘重合为同一个点，
    // 贴着眼角外侧的一列格子会有两个顶点塌到眼角 → 在这里去重后扇形三角化，形成干净的三角形眼角扇。
    const loop: number[] = [];
    for (const id of [a, d, c, b]) if (loop[loop.length - 1] !== id) loop.push(id);
    if (loop.length > 1 && loop[0] === loop[loop.length - 1]) loop.pop();
    if (loop.length < 3) continue;
    faces.push(loop);
    for (let k = 1; k + 1 < loop.length; k += 1) indices.push(loop[0]!, loop[k]!, loop[k + 1]!);
  }

  {
    for (let fi = 0; fi < faces.length; fi += 1) {
      const f = faces[fi]!;
      for (let a = 0; a < f.length; a += 1) for (let b = a + 1; b < f.length; b += 1) {
        const pa = f[a]!, pb = f[b]!;
        const dx = positions[pa * 3]! - positions[pb * 3]!, dy = positions[pa * 3 + 1]! - positions[pb * 3 + 1]!, dz = positions[pa * 3 + 2]! - positions[pb * 3 + 2]!;
        if (dx * dx + dy * dy + dz * dz < 1e-12) {
          const keyOf = (id: number): string => { for (let k = 0; k < gridToVertex.length; k += 1) if (gridToVertex[k] === id) return `${Math.floor(k / cols)}:${k % cols}(y=${(rows[Math.floor(k / cols)]!.y * 1000).toFixed(2)})`; return "?"; };
          throw new Error(`faceCage degen ${fi} ids=${pa}@${keyOf(pa)},${pb}@${keyOf(pb)} posmm=${(positions[pa*3]*1000).toFixed(2)},${(positions[pa*3+1]*1000).toFixed(2)},${(positions[pa*3+2]*1000).toFixed(2)} tel=eyeTop${iEyeTop},eyeBot${iEyeBot},mTop${iMouthTop},mBot${iMouthBot}`);
        }
      }
    }
  }
  // ─── 基础表情 morph targets（控制笼位移场）──────────────────────

  // 全部由 landmark 推导，不按网格硬编码顶点号；位移场定义在面形同一局部坐标系，
  // 后续 ops.subdiv 用「线性差分」把笼位移传播到细分后顶点（见 topology/subdiv.ts）。
  const exprScale = spec.expressions;
  const morphTargets: { name: string; deltas: Float32Array }[] = [];
  const cut = (w: number): number => (w < 1e-4 ? 0 : w);
  const pushMorph = (name: string, fn: (p: readonly [number, number, number]) => [number, number, number] | null): void => {
    const scale = exprScale[name] ?? 1;
    if (scale === 0) return;
    const deltas = new Float32Array(vertexRest.length * 3);
    let maxAbs = 0;
    for (let v = 0; v < vertexRest.length; v += 1) {
      const p = vertexRest[v]!;
      const d = fn(p);
      if (!d) continue;
      const dx = d[0] * scale;
      const dy = d[1] * scale;
      const dz = d[2] * scale;
      deltas[v * 3] = dx;
      deltas[v * 3 + 1] = dy;
      deltas[v * 3 + 2] = dz;
      maxAbs = Math.max(maxAbs, Math.abs(dx), Math.abs(dy), Math.abs(dz));
    }
    if (maxAbs > 1e-9) morphTargets.push({ name, deltas });
  };

  const eye = lm.eye;
  const eyeSide = (p: readonly [number, number, number], side: -1 | 1) => {
    if (p[0] * side <= 0) return null;
    const dx = (Math.abs(p[0]) - eye.x) / eye.halfWidth;
    const wx = cut(1 - smoothstep(0.95, 1.45, Math.abs(dx)));
    if (wx <= 0) return null;
    const dy = p[1] - eye.y;
    const upper = dy >= 0 ? cut(1 - smoothstep(eye.halfHeight * 0.95, eye.halfHeight * 2.0, dy)) : 0;
    const lower = dy < 0 ? cut(1 - smoothstep(eye.halfHeight * 0.92, eye.halfHeight * 1.75, -dy)) : 0;
    return { wx, upper, lower };
  };
  const eyeCollapse = (side: -1 | 1, upperGain: number, lowerGain: number) => {
    return (p: readonly [number, number, number]): [number, number, number] | null => {
      const w = eyeSide(p, side);
      if (!w) return null;
      const topTarget = eye.y + eye.gap * 0.5;
      const botTarget = eye.y - eye.gap * 0.5;
      if (p[1] >= eye.y) {
        const dy = -(p[1] - topTarget) * w.wx * w.upper * upperGain;
        const dz = 0.0009 * w.wx * w.upper * upperGain;
        if (Math.abs(dy) + Math.abs(dz) < 1e-8) return null;
        return [0, dy, dz];
      }
      const dy = -(p[1] - botTarget) * w.wx * w.lower * lowerGain;
      if (Math.abs(dy) < 1e-8) return null;
      return [0, dy, 0];
    };
  };
  pushMorph("blinkL", eyeCollapse(-1, 1, 0.28));
  pushMorph("blinkR", eyeCollapse(1, 1, 0.28));
  pushMorph("squintL", eyeCollapse(-1, 0.10, 0.45));
  pushMorph("squintR", eyeCollapse(1, 0.10, 0.45));

  const browWeight = (p: readonly [number, number, number], side: -1 | 1): number => {
    if (p[0] * side <= 0) return 0;
    const xw = cut(Math.exp(-(((Math.abs(p[0]) - eye.x * 1.02) / (eye.halfWidth * 1.45)) ** 2)));
    const yw = cut(Math.exp(-(((p[1] - lm.brow.y) / (eye.halfHeight * 1.15)) ** 2)));
    return xw * yw;
  };
  const browExpr = (side: -1 | 1, dy: number, dz: number) => {
    return (p: readonly [number, number, number]): [number, number, number] | null => {
      const w = browWeight(p, side);
      if (w <= 0) return null;
      return [0, dy * w, dz * w];
    };
  };
  pushMorph("browUpL", browExpr(-1, 0.0032, 0.0005));
  pushMorph("browUpR", browExpr(1, 0.0032, 0.0005));
  pushMorph("browDownL", browExpr(-1, -0.0026, -0.0004));
  pushMorph("browDownR", browExpr(1, -0.0026, -0.0004));

  const jawPivot: [number, number, number] = [0, eye.y + 0.010, -0.020];
  pushMorph("jawOpen", (p) => {
    // 上唇以上不动，下唇以下（含下巴、下颌底）整片随下颌绕铰点旋转：下巴往下 + 稍往后。
    const mouth = lm.mouth;
    const jawW = p[1] <= mouth.y ? 1 : 1 - smoothstep(mouth.y, mouth.y + 0.0010, p[1]);
    if (jawW <= 0) return null;
    const frontW = smoothstep(-0.025, 0.030, p[2]);
    const theta = 0.24 * jawW * frontW;
    if (theta <= 1e-6) return null;
    const ry = p[1] - jawPivot[1];
    const rz = p[2] - jawPivot[2];
    const c = Math.cos(theta);
    const s = Math.sin(theta);
    return [0, ry * c - rz * s - ry, ry * s + rz * c - rz];
  });

  const mouth = lm.mouth;
  const cornerWeight = (p: readonly [number, number, number], side: -1 | 1): number => {
    const dx = (p[0] - side * mouth.halfWidth) / (mouth.halfWidth * 0.62);
    const dy = (p[1] - mouth.y) / 0.0062;
    return cut(Math.exp(-(dx * dx + dy * dy)));
  };
  const cheekWeight = (p: readonly [number, number, number], side: -1 | 1): number => {
    if (p[0] * side <= 0) return 0;
    const dx = (Math.abs(p[0]) - eye.x * 1.38) / 0.020;
    const dy = (p[1] - (mouth.y + 0.012)) / 0.016;
    return cut(Math.exp(-(dx * dx + dy * dy)));
  };
  const smileExpr = (side: -1 | 1) => {
    return (p: readonly [number, number, number]): [number, number, number] | null => {
      const cw = cornerWeight(p, side);
      const kw = cheekWeight(p, side);
      if (cw <= 0 && kw <= 0) return null;
      return [side * 0.0026 * cw, 0.0030 * cw + 0.0018 * kw, -0.0020 * cw + 0.0006 * kw];
    };
  };
  pushMorph("smileL", smileExpr(-1));
  pushMorph("smileR", smileExpr(1));
  pushMorph("mouthWide", (p) => {
    const cw = cut(Math.max(cornerWeight(p, -1), cornerWeight(p, 1)));
    if (cw <= 0) return null;
    const sign = p[0] >= 0 ? 1 : -1;
    return [sign * 0.0024 * cw, 0, -0.0008 * cw];
  });
  pushMorph("mouthPucker", (p) => {
    const cw = cut(Math.max(cornerWeight(p, -1), cornerWeight(p, 1)));
    const centerW = cut(Math.exp(-((p[0] / (mouth.halfWidth * 2.0)) ** 2 + ((p[1] - mouth.y) / 0.0055) ** 2)));
    if (cw <= 0 && centerW <= 0) return null;
    const sign = p[0] >= 0 ? 1 : -1;
    return [-sign * 0.0022 * cw, 0.0006 * centerW, 0.0020 * cw + 0.0016 * centerW];
  });
  pushMorph("noseSneer", (p) => {
    const n = lm.nose;
    const alaW = cut(Math.exp(-(((Math.abs(p[0]) - n.width * 0.58) / (n.width * 0.36)) ** 2 + ((p[1] - n.baseY - 0.002) / 0.0052) ** 2)));
    const bridgeW = cut(Math.exp(-((p[0] / 0.006) ** 2 + ((p[1] - (n.tipY + 0.006)) / 0.009) ** 2)));
    if (alaW <= 0 && bridgeW <= 0) return null;
    return [0, 0.0016 * alaW + 0.0012 * bridgeW, -0.0010 * alaW];
  });
  pushMorph("cheekPuff", (p) => {
    const w = cheekWeight(p, 1) + cheekWeight(p, -1);
    if (w <= 0) return null;
    const sign = p[0] >= 0 ? 1 : -1;
    return [sign * 0.0018 * w, 0.0004 * w, 0.0022 * w];
  });
  const geometry = new THREE.BufferGeometry();
  geometry.userData["morphTargets"] = morphTargets;
  geometry.setAttribute("position", new THREE.BufferAttribute(new Float32Array(positions), 3));
  geometry.setAttribute("uv", new THREE.BufferAttribute(new Float32Array(uvs), 2));
  if (spec.tint) {
    const colors = new Float32Array((positions.length / 3) * 3);
    for (let v = 0; v < positions.length / 3; v += 1) {
      const c = tintColorAt([positions[v * 3]!, positions[v * 3 + 1]!, positions[v * 3 + 2]!], lm, spec.tint);
      colors[v * 3] = c[0];
      colors[v * 3 + 1] = c[1];
      colors[v * 3 + 2] = c[2];
    }
    geometry.setAttribute("color", new THREE.BufferAttribute(colors, 3));
  }
  geometry.setIndex(indices.length > 65535 ? new THREE.Uint32BufferAttribute(indices, 1) : new THREE.Uint16BufferAttribute(indices, 1));
  geometry.computeVertexNormals();
  declareSurfaceFaces(geometry, faces);
  geometry.userData["faceCage"] = {
    columns: cols,
    rows: rows.length,
    cageQuads: faces.length,
    cageTriangles: faces.length * 2,
    holes: holes.map((hole) => ({ ...hole, columns: hole.colEnd - hole.colStart, rows: hole.rowEnd - hole.rowStart })),
    landmarks: lm,
    rowTags: Object.fromEntries(rows.map((row, index) => [row.tag ?? `row${index}`, index])),
  };
  return geometry;
}

function readExpressions(raw: unknown): Readonly<Record<string, number>> {
  if (raw === undefined) return DEFAULT_EXPRESSIONS;
  if (!raw || typeof raw !== "object" || Array.isArray(raw)) throw new Error("faceCage: expressions 必须是 {名称: 强度} 对象");
  const row = raw as Record<string, unknown>;
  const known = new Set<string>(FACE_EXPRESSION_NAMES);
  for (const key of Object.keys(row)) {
    if (!known.has(key)) throw new Error(`faceCage: 未知表情 ${key}（可选：${FACE_EXPRESSION_NAMES.join(", ")}）`);
  }
  return Object.fromEntries(FACE_EXPRESSION_NAMES.map((name) => [name, num(row[name], `expressions.${name}`, 1)]));
}

function readRgb(raw: unknown, label: string): [number, number, number] {
  if (!Array.isArray(raw) || raw.length < 3) throw new Error(`faceCage: ${label} 必须是 [r,g,b]`);
  return [num(raw[0], `${label}[0]`), num(raw[1], `${label}[1]`), num(raw[2], `${label}[2]`)];
}

function readTintRegion(raw: unknown, label: string): TintRegion | undefined {
  if (raw === undefined) return undefined;
  if (!raw || typeof raw !== "object" || Array.isArray(raw)) throw new Error(`faceCage: ${label} 必须是 {color,strength}`);
  const row = raw as Record<string, unknown>;
  return {
    color: readRgb(row["color"], `${label}.color`),
    strength: num(row["strength"], `${label}.strength`, 1),
  };
}

function readTint(raw: unknown): FaceTintSpec | null {
  if (raw === undefined) return null;
  if (!raw || typeof raw !== "object" || Array.isArray(raw)) throw new Error("faceCage: tint 必须是对象");
  const row = raw as Record<string, unknown>;
  const base = readRgb(row["base"], "tint.base");
  if (base.some((v) => !(v > 0))) throw new Error("faceCage: tint.base 各分量必须为正");
  const lips = readTintRegion(row["lips"], "tint.lips");
  const cheek = readTintRegion(row["cheek"], "tint.cheek");
  const eyeSocket = readTintRegion(row["eyeSocket"], "tint.eyeSocket");
  return {
    base,
    ...(lips ? { lips } : {}),
    ...(cheek ? { cheek } : {}),
    ...(eyeSocket ? { eyeSocket } : {}),
  };
}

/** 区域乘色：把目标色换算为相对 base 的乘数，再按区域权重线性混入（COLOR_0 直接乘到 baseColor）。 */
function tintColorAt(
  p: readonly [number, number, number],
  lm: FaceLandmarks,
  tint: FaceTintSpec,
): [number, number, number] {
  const out: [number, number, number] = [1, 1, 1];
  const front = smoothstep(0.0, 0.03, p[2]);
  if (front <= 0) return out;
  const apply = (region: TintRegion | undefined, w: number): void => {
    if (!region) return;
    const f = Math.max(0, Math.min(1, region.strength * w * front));
    if (f <= 0) return;
    for (let c = 0; c < 3; c += 1) {
      const mult = Math.max(0, Math.min(1.2, region.color[c]! / tint.base[c]!));
      out[c] = out[c]! * (1 + (mult - 1) * f);
    }
  };
  // 唇红：沿口裂的横椭圆，覆盖上下唇体（不含下唇以下）。
  const lips = tint.lips;
  if (lips) {
    const dx = p[0] / (lm.mouth.halfWidth * 0.86);
    const dy = (p[1] - lm.mouth.y) / (lm.mouth.rowSpread * 1.02);
    const r = Math.hypot(dx, dy);
    apply(lips, 1 - smoothstep(0.55, 1.0, r));
  }
  // 颊红：眼外下方两团高斯。
  const cheek = tint.cheek;
  if (cheek) {
    const dx = (Math.abs(p[0]) - lm.eye.x * 1.18) / 0.020;
    const dy = (p[1] - (lm.mouth.y + 0.022)) / 0.013;
    apply(cheek, Math.exp(-(dx * dx + dy * dy)));
  }
  // 眼窝暗部（AO 近似）：眼裂外一圈椭圆。
  const eyeSocket = tint.eyeSocket;
  if (eyeSocket) {
    const dx = (Math.abs(p[0]) - lm.eye.x) / (lm.eye.halfWidth * 1.35);
    const dy = (p[1] - lm.eye.y) / (lm.eye.halfHeight * 1.75);
    apply(eyeSocket, Math.exp(-(dx * dx + dy * dy)));
  }
  return out;
}

function readSpec(params: Readonly<Record<string, unknown>>): FaceCageSpec {
  const profile = readProfile(params["profile"]);
  const columnsRaw = params["columns"];
  const columns = columnsRaw === undefined ? 64 : num(columnsRaw, "columns");
  if (!Number.isInteger(columns) || columns < 24 || columns > 128 || columns % 4 !== 0) {
    throw new Error("faceCage: columns 必须是 24–128 的 4 的倍数");
  }
  const powerRaw = params["power"];
  let power: number | readonly Knot[] = 2;
  if (typeof powerRaw === "number") power = num(powerRaw, "power");
  else if (powerRaw !== undefined) {
    const knots = readKnots(powerRaw, "power");
    if (!knots) throw new Error("faceCage: power 不能为空");
    power = knots;
  }
  const harmonics = readHarmonics(params["harmonics"]);
  const landmarks = readLandmarks(params["landmarks"]);
  const sculpt = readSculpt(params["sculpt"]);
  const expressions = readExpressions(params["expressions"]);
  const tint = readTint(params["tint"]);
  return { profile, power, harmonics, columns, landmarks, sculpt, expressions, tint };
}

export function createFaceCageProp(emit: PropEmit): PropBuilderEntry {
  const schema = {
    kind: "faceCage",
    params: [
      {
        name: "profile",
        type: "array<[y,cz,rx,rz]>",
        default: "required",
        note: "头型站表（米，y 递增）。与 paramGrid 的 section.profile 同一口径",
      },
      {
        name: "power",
        type: "number|array<[t,value]>",
        default: "2",
        note: "截面超椭圆指数（可随高度变化）",
      },
      {
        name: "harmonics",
        type: "array<{k,ampX,ampZ,phaseDeg}>",
        default: "[]",
        note: "环向谐波（a 下颌角/鼻脊），amp 可为常量或 [t,v] 曲线",
      },
      {
        name: "columns",
        type: "number",
        default: "64",
        note: "环向四边格数（4 的倍数；眼睛/嘴占整数格，镜像自动对齐）",
      },
      {
        name: "landmarks",
        type: "{eye,brow,mouth,nose,cheek,chin}",
        default: "required",
        note: "五官 landmark（米）：eye{x,y,halfWidth,halfHeight,tilt,gap}、mouth{y,halfWidth,slit,cornerLift,rowSpread}、nose{tipY,baseY,width,projection}",
      },
      {
        name: "sculpt",
        type: "{socket,brow,lidFold,lidBag,cheekbone,cheek,temple,noseBridge,noseTip,ala,nostril,philtrum,lipUpper,lipLower,mouthCorner,chinCleft,chin,jaw}",
        default: "内置默认",
        note: "五官雕刻场强度（米；正值沿法线外凸）",
      },
      {
        name: "tint",
        type: "{base:[r,g,b],lips?:{color,strength},cheek?:{color,strength},eyeSocket?:{color,strength}}",
        default: "无（不写 COLOR_0）",
        note: "M1 语义分区着色：目标色相对 base 换算为 COLOR_0 乘数（唇红/颊红/眼窝暗部），随 Catmull-Clark 传播",
      },
      { name: "material", type: "string", default: "m_default", note: "材质 id" },
      { name: "ops", type: "{subdiv:{levels,cage,crease}}", default: "由节点声明", note: "配合 ops.subdiv cage=polygon 使用" },
    ],
  } as const;

  const builder: PropBuilder = {
    kind: schema.kind,
    build(ctx, params, object) {
      const spec = readSpec(params);
      emit(ctx, "faceCage", params, object, () => buildFaceCage(spec));
    },
  };

  return { schema, builder };
}
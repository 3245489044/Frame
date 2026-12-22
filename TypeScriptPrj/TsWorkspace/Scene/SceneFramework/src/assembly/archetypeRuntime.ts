/**
 * 参数化道具运行时（纯计算，不依赖 THREE / DOM）。
 *
 * 这里承载「一族道具 = 一个构建器 + 一组参数」的公共部分：
 *   MATERIALS       材质表（紧凑配方 materials 行的唯一来源）
 *   PartSpec        零件规格（作者/生成器写的东西，语义化）
 *   toRow()         规格 → 紧凑行（量化口径与历史生成器一致，保证字节可复现）
 *   buildPropRecipe 规格 → 可直接烘焙的紧凑配方
 *
 * 设计约束：
 *  - 无表达式解释器：构建器就是普通函数，参数直接参与运算，运行期零解析开销。
 *  - 数值一律走 r4 四位量化，行序与历史配方一致，因此同一规格换机器也产出同一串字节。
 */

export type Vec3 = [number, number, number];

import { composeWheelParts, type DetailLevel } from "./component.js";
import { roundTo } from "../math/num.js";
import { ROW_KIND_SCHEMA, rowExtraFields } from "./rowSchema.js";
import { opParamDefault, opsTriangleCount, SUBDIV_MAX_LEVELS } from "../ir/contract/opsContracts.js";

export interface MaterialDef {
  id: string;
  color: Vec3;
  rough: number;
  metal: number;
  surface: number;
  emissive?: Vec3;
  /** 显式材质族（光学/非 PBR 类声明；随行尾段透传）。 */
  family?: string;
  /** 光学行为声明（optical 维度；随行尾段透传，SceneBake compact 写入 GLB extras.optical）。 */
  optical?: Record<string, unknown>;
}

export const MATERIALS: Record<string, MaterialDef> = {
  wood: { id: "m_wood", color: [0.36, 0.27, 0.17], rough: 0.9, metal: 0, surface: 4 },
  woodLight: { id: "m_wood_light", color: [0.52, 0.42, 0.27], rough: 0.88, metal: 0, surface: 5 },
  plywood: { id: "m_plywood", color: [0.6, 0.5, 0.33], rough: 0.86, metal: 0, surface: 4 },
  steel: { id: "m_steel", color: [0.42, 0.45, 0.47], rough: 0.5, metal: 0.72, surface: 2 },
  galv: { id: "m_galv", color: [0.55, 0.57, 0.58], rough: 0.55, metal: 0.6, surface: 2 },
  dark: { id: "m_dark", color: [0.13, 0.14, 0.15], rough: 0.68, metal: 0.55, surface: 2 },
  rust: { id: "m_rust", color: [0.38, 0.2, 0.12], rough: 0.85, metal: 0.35, surface: 2 },
  blue: { id: "m_blue", color: [0.1, 0.19, 0.28], rough: 0.7, metal: 0.28, surface: 3 },
  green: { id: "m_green", color: [0.13, 0.25, 0.19], rough: 0.75, metal: 0.2, surface: 3 },
  red: { id: "m_red", color: [0.48, 0.1, 0.08], rough: 0.72, metal: 0.25, surface: 3 },
  orange: { id: "m_orange", color: [0.74, 0.2, 0.03], rough: 0.62, metal: 0.05, surface: 3 },
  yellow: { id: "m_yellow", color: [0.72, 0.53, 0.08], rough: 0.62, metal: 0.1, surface: 3 },
  white: { id: "m_white", color: [0.8, 0.8, 0.77], rough: 0.6, metal: 0.05, surface: 3 },
  concrete: { id: "m_concrete", color: [0.52, 0.52, 0.49], rough: 0.86, metal: 0.02, surface: 1 },
  concreteDark: { id: "m_concrete_dark", color: [0.4, 0.4, 0.37], rough: 0.88, metal: 0.02, surface: 1 },
  rubber: { id: "m_rubber", color: [0.06, 0.06, 0.065], rough: 0.92, metal: 0, surface: 6 },
  fabric: { id: "m_fabric", color: [0.22, 0.24, 0.28], rough: 0.95, metal: 0, surface: 7 },
  camo: { id: "m_camo", color: [0.24, 0.27, 0.19], rough: 0.95, metal: 0, surface: 7 },
  sand: { id: "m_sand", color: [0.5, 0.44, 0.3], rough: 0.95, metal: 0, surface: 7 },
  tarp: { id: "m_tarp", color: [0.14, 0.22, 0.32], rough: 0.95, metal: 0, surface: 7 },
  // 玻璃族：surface 0（不挂 PBR 程序化表面），由尾段 optical 声明反射/透明策略。
  glass: {
    id: "m_glass",
    color: [0.05, 0.085, 0.095],
    rough: 0.06,
    metal: 0,
    surface: 0,
    family: "glass",
    optical: {
      class: "coated",
      reflection: {
        env: 1.4,
        clearcoat: 1,
        clearcoatRoughness: 0.03,
        gradient: { axis: "world-y", top: [0.16, 0.22, 0.26], bottom: [0.03, 0.045, 0.05] },
      },
      render: { castShadow: false },
    },
  },
  glassDark: {
    id: "m_glass_dark",
    color: [0.025, 0.04, 0.05],
    rough: 0.05,
    metal: 0,
    surface: 0,
    family: "glass",
    optical: {
      class: "coated",
      reflection: {
        env: 1,
        clearcoat: 0.85,
        clearcoatRoughness: 0.05,
        gradient: { axis: "world-y", top: [0.08, 0.11, 0.14], bottom: [0.015, 0.02, 0.025] },
      },
      render: { castShadow: false },
    },
  },
  plasticGreen: { id: "m_plastic_green", color: [0.12, 0.3, 0.2], rough: 0.6, metal: 0.05, surface: 3 },
  plasticBlue: { id: "m_plastic_blue", color: [0.1, 0.22, 0.4], rough: 0.6, metal: 0.05, surface: 3 },
  plasticGrey: { id: "m_plastic_grey", color: [0.4, 0.42, 0.42], rough: 0.65, metal: 0.05, surface: 3 },
  lampRed: { id: "m_lamp_red", color: [0.8, 0.08, 0.03], rough: 0.4, metal: 0.1, surface: 3, emissive: [1, 0.15, 0.05] },
  lampWhite: { id: "m_lamp_white", color: [0.85, 0.85, 0.78], rough: 0.4, metal: 0.05, surface: 3, emissive: [1, 0.95, 0.8] },
  charcoal: { id: "m_charcoal", color: [0.09, 0.08, 0.075], rough: 0.9, metal: 0.1, surface: 1 },
  water: { id: "m_water", color: [0.1, 0.18, 0.21], rough: 0.12, metal: 0.15, surface: 2 },
};

/** 零件类型：c 盒 / w 墙板 / p 柱 / t 管 / l 旋成 / e 椭球 / x 挤出 / s 扫掠 / f 地坪 / n 参数板 / r 垂条 / q 环带 / h 面片 / g 参数域网格 / z 多实体 */
export type PartKind = "c" | "w" | "p" | "t" | "l" | "e" | "x" | "s" | "f" | "n" | "r" | "q" | "h" | "g" | "z";

export interface PartSpec {
  k: PartKind;
  /** 零件中心（不是最小角） */
  pos: Vec3;
  mat: string;
  /** 全尺寸（c/w/e） */
  size?: Vec3;
  bevel?: number;
  /**
   * 圆角比例：半径 = br × 最小边（与 `bevel` 二选一，比例优先）。
   *
   * 存在的理由不是"多一个字段"，而是同一个族的形状不该随尺寸漂移：绝对值写死时，
   * 0.6 m 与 1.5 m 两档的圆角占边长比例会从 2% 掉到 0.8%，读起来像两种工艺。
   * 比例只在写入侧参与解析（`resolveBevel`），行里落的仍是绝对值，下游解码器不用改。
   * 写 `"auto"` 表示按 `bevelRatioFor(minSide)` 的档位取比例——族代码不再自己挑数字。
   */
  br?: number | "auto";
  bs?: number;
  bl?: number;
  /**
   * 曲面修饰（沿轴半径函数）：烘焙层 `applyWarp` 的入参。
   * 只改顶点、不改拓扑，因此 triOf 不用管它；配方行里落在尾槽 `w`。
   */
  warp?: unknown;
  /** 柱：半径 / 高；管：半径 / 长 */
  r?: number;
  h?: number;
  len?: number;
  seg?: number;
  /** 端部圆角：柱 p 与管 t 共用（行第 6 槽；管的口径对齐 builder pipe.fillet，不是壁厚）。 */
  fil?: number;
  /** 壳厚：仅旋成 l 与扫掠 s 用（行第 6 / 7 槽）。 */
  thick?: number;
  /** 旋成：剖面 [半径, 轴向] */
  profile?: [number, number][];
  /** 挤出：XY 平面轮廓 [x, y]（相对零件中心），沿 +Z 挤出 depth */
  outline?: [number, number][];
  depth?: number;
  /**
   * 挤出 + 路径扫掠（P1-1 profileSweep，行尾 extra `path / scale / twist / holes`）：
   * 带 `path` 时轮廓改为沿 path 逐站扫掠（不再沿 +Z 拉伸，depth 槽保留但不参与几何）；
   * `scale` = [[t, s]] 沿归一化弧长的缩放表，`twist` = [[t, 度]] 绕切向扭转表，`holes` = 孔环点列表。
   * 无 `path` 时以上字段一律不生效，老 `x` 行语义不变。
   */
  path?: Vec3[];
  scale?: [number, number][];
  twist?: [number, number][];
  refine?: number;
  rings?: number;
  /** 扫掠：脊线控制点（世界/局部坐标，行内自带中心）与截面半径 */
  spine?: Vec3[];
  radii?: number | number[];
  sides?: number;
  /**
   * 尾槽 extra 字典字段（P1-1）：字段名与 `ROW_EXTRA_SCHEMA` 的 `field` 一一对应，
   * 只有登记在该行码 encodable 表里的字段才会写进行尾字典（见 rowSchema.ts）。
   */
  adaptive?: boolean;
  stationBudget?: number;
  arcStartDeg?: number;
  arcLengthDeg?: number;
  arcStartEndDeg?: number;
  arcLengthEndDeg?: number;
  pleats?: unknown;
  ringSpacing?: string;
  ripple?: unknown;
  plates?: unknown;
  widthAxis?: string;
  section?: unknown;
  clampToSpine?: boolean;
  capStart?: boolean;
  capEnd?: boolean;
  relief?: unknown;
  openings?: unknown;
  /** 参数板 n：截面站表 [{t,r,arc?}]、下摆 hem、自由轮廓 panelOutline、皱褶 wrinkle。 */
  sections?: unknown;
  hem?: unknown;
  panelOutline?: unknown;
  wrinkle?: unknown;
  /** 垂条 r：起点 / 条数 / 长度 / 跨距 / 推进 / 起止宽 / 弯曲 / 波数 / 振幅 / 站数。 */
  from?: Vec3;
  count?: number;
  length?: number;
  spread?: number;
  width?: number;
  widthEnd?: number;
  bend?: number;
  waveCycles?: number;
  waveAmplitude?: number;
  stations?: number;
  /** 环带 q：闭环表 / 环带表。 */
  loops?: unknown;
  bands?: unknown;
  /** 面片布局 h：命名曲线 / Coons 片 / 环带片。 */
  curves?: unknown;
  patches?: unknown;
  /** 参数域网格 g：映射 / 孔表 / 归一化线 / 格数 / 域内形变。 */
  map?: unknown;
  holes?: unknown;
  uLines?: unknown;
  vLines?: unknown;
  nu?: number;
  nv?: number;
  gridField?: unknown;
  /** 多实体 z：材质桶 / 实体表 / 折痕角 / 接触 AO。 */
  buckets?: unknown;
  parts?: unknown;
  crease?: number;
  ao?: unknown;
  /** 通用算子栈尾槽（P1-2）：`{ subdiv?: { levels, boundary, crease } }`，字段名同 UNIVERSAL_EXTRA.field。 */
  ops?: RowOpsSpec;
  /** 弧度 */
  rot?: Vec3;
}

/**
 * 通用算子栈 `ops`（契约真源见 `ir/contract/opsContracts.ts::OPS_CONTRACTS`）：
 *   - `sweep`（生成式）：`{ path, profile, width?, height?, holes?, scale?, twist? }`
 *   - `subdiv`（P1-2）：`{ levels, boundary, crease }`
 *   - `normals`（B0-3）：`{ autoSmooth: 30 | (0,180] | false, weighted: boolean }`
 * 形状由 SceneBake `bake/ops/ops.ts` 的 `RowOpsDecl` 校验；这里只保留三角数 / 反推需要的字段。
 */
export interface SubdivOpSpec {
  levels?: number;
  boundary?: "edge" | "corner";
  crease?: { angle?: number; edges?: number[] };
}
export interface NormalsOpSpec {
  autoSmooth?: number | false;
  weighted?: boolean;
}
/** ops.bevel（B1-1）：`{ width, segments, angle, clampOverlap }`。 */
export interface BevelOpSpec {
  width: number;
  segments?: number;
  angle?: number;
  clampOverlap?: boolean;
}
/** ops.cut（B1-2）：`{ plane: { point, normal }, keep?, cap? }`。 */
export interface CutOpSpec {
  plane: { point: Vec3; normal: Vec3 };
  keep?: "positive" | "negative" | "both";
  cap?: boolean;
}
/** ops.deform（B1-3）：`{ bend?, twist? }`。 */
export interface DeformOpSpec {
  bend?: { angle: number; axis?: "x" | "y" | "z"; toward?: "x" | "y" | "z" };
  twist?: { angle: number; axis?: "x" | "y" | "z" };
}
/** ops.conform（B1-4）：`{ target, offset?, mode? }`。 */
export interface ConformOpSpec {
  target: Record<string, unknown>;
  offset?: number;
  mode?: "project" | "outward";
}
/** ops.displace（B1-5）：`{ ripple?, noise? }`。 */
export interface DisplaceOpSpec {
  ripple?: { amplitude: number; cycles: number; phase?: number };
  noise?: { amplitude: number; freq: number; octaves: number; seed?: number };
}
export interface RowOpsSpec {
  sweep?: Record<string, unknown>;
  subdiv?: SubdivOpSpec;
  bevel?: BevelOpSpec;
  cut?: CutOpSpec;
  deform?: DeformOpSpec;
  conform?: ConformOpSpec;
  displace?: DisplaceOpSpec;
  normals?: NormalsOpSpec;
}

export type CompactRow = Array<number | string | object | null>;
export type CompactMaterialRow = [string, Vec3, number, number, number, ...unknown[]];
export type CompactBudget =
  | [number, number, number]
  | { maxTriangles: number; maxMeshes: number; preview: { minCoverage: number; views: string[] } };

export interface CompactRecipe {
  seed: number;
  parts: CompactRow[];
  materials: CompactMaterialRow[];
  budget: CompactBudget;
}

export interface ParamDecl {
  name: string;
  type: "number" | "enum" | "bool";
  min?: number;
  max?: number;
  default: number | string | boolean;
  values?: string[];
  unit?: string;
  zh?: string;
}

export type ParamValues = Record<string, number | string | boolean>;

export interface PropGroup {
  /** 声明式参数表：越界即报错，不做钳制 */
  params: ParamDecl[];
  /** 预览覆盖度（预算第三项） */
  coverage: number;
  /** 需要多视角时给出视角名（iso/top/front/back），预算随之切换成对象形态 */
  views?: string[];
  /** 构建器：参数 → 零件规格（行序即产物顺序） */
  build: (p: ParamValues) => PartSpec[];
  note?: string;
}

export const r4 = (v: number): number => {
  const out = roundTo(v, 4);
  return out === 0 ? 0 : out; // 归一 -0，保证逐字节比较与 JSON 往返稳定
};
/** 结构槽数值叶统一 r4：编译期求值/反推重建产生的浮点尾差不得进入行字节。 */
function roundLeaves<T>(value: T): T {
  if (typeof value === "number") return r4(value as number) as unknown as T;
  if (Array.isArray(value)) return value.map((item) => roundLeaves(item)) as unknown as T;
  if (value && typeof value === "object") {
    const out: Record<string, unknown> = {};
    for (const [k, v] of Object.entries(value as Record<string, unknown>)) out[k] = roundLeaves(v);
    return out as T;
  }
  return value;
}
export const vec3 = (v: Vec3): Vec3 => [r4(v[0]), r4(v[1]), r4(v[2])];

/**
 * 圆角半径的唯一解析口：比例（`br`）优先，否则用绝对值（`bevel`），并按最小边钳制。
 *
 * 写入（toRow）、估算（triOf）、默认段数（defaultBevelSegments）三处必须走同一个函数，
 * 否则"行字节 / 三角口径 / 段数"会各算各的——历史上这三处漂移过三次。
 */
export function resolveBevel(p: PartSpec): number {
  const size = (p.size as Vec3 | undefined) ?? [0, 0, 0];
  const minSide = Math.min(...size.map((v) => Math.abs(v)));
  const br = p.br === "auto" ? bevelRatioFor(minSide) : p.br;
  const raw = br !== undefined
    ? br * minSide
    : (p.bevel ?? (p.k === "w" ? ROW_KIND_SCHEMA.w.bevel : p.k === "f" ? ROW_KIND_SCHEMA.f.bevel : ROW_KIND_SCHEMA.c.bevel));
  if (!(raw > 0) || !(minSide > 0)) return 0;
  return Math.min(raw, minSide * 0.2);
}

/** 鼓腹比例上限：与烘焙端 Minkowski 圆角盒同一钳制（scene-framework-three roundedBox.js）。 */
export const BULGE_RATIO_CAP = 0.08;

/**
 * 有效鼓腹量（米）：`min(bl, 最小边 × BULGE_RATIO_CAP)`。
 * 烘焙端在半径 ≤ 0 时走直角盒分支、不消费 bulge，因此调用方须与 resolveBevel 一起判断。
 */
export function resolveBulge(p: PartSpec): number {
  const size = (p.size as Vec3 | undefined) ?? [0, 0, 0];
  const minSide = Math.min(...size.map((v) => Math.abs(v)));
  const raw = p.bl ?? 0;
  return raw > 0 && minSide > 0 ? Math.min(raw, minSide * BULGE_RATIO_CAP) : 0;
}

/**
 * 鼓腹增面：烘焙端在 bulge > 0 时把 6 个主面各切成 n×n 格（n = max(2, min(segments, 4))），
 * 平盒时每面 1 格。实测增量（scene-framework-three roundedBoxGeometry）：
 * s=1 → 44→80（+36）、s=2 → 108→144（+36）、s=3 → 204→300（+96）、s=4 → 332→512（+180）。
 * triOf 必须计入，否则预算（budgetOf）与预算门禁会低估鼓腹件。
 */
export function bulgeTriangleDelta(segments: number): number {
  const n = Math.max(2, Math.min(Math.round(segments), 4));
  return 6 * (n * n - 1) * 2;
}

/** 行尾 extra 字典的唯一写口：按 `ROW_EXTRA_SCHEMA[行码]` 从 PartSpec 取 encodable 字段。 */
function extraOfRow(p: PartSpec): Record<string, unknown> | undefined {
  const fields = rowExtraFields(p.k);
  if (!fields.length) return undefined;
  const spec = p as unknown as Record<string, unknown>;
  const extra: Record<string, unknown> = {};
  for (const field of fields) {
    const raw = spec[field.field];
    if (raw === undefined) continue;
    // 盒类保留历史省字节口径：bevelSegments 等于缺省 2 时不写进字典（行字节与旧库一致）。
    if ((p.k === "c" || p.k === "w" || p.k === "f") && field.field === "bs" && raw === ROW_KIND_SCHEMA.c.bevelSegments) continue;
    extra[field.key] = field.numeric && typeof raw === "number" ? r4(raw) : raw;
  }
  return Object.keys(extra).length > 0 ? extra : undefined;
}

/** 行尾布局统一为 `[rot?, extra?]`：有字典而没旋转时写 `0` 占位，字典永远落在最后一格。 */
function tailOf(rot: Vec3 | undefined, extra: Record<string, unknown> | undefined): CompactRow {
  if (rot || extra) return [rot ?? 0, ...(extra ? [extra] : [])];
  return [];
}

export function toRow(p: PartSpec, mi: number): CompactRow {
  const rot = p.rot ? vec3(p.rot) : undefined;
  const extra = extraOfRow(p);
  if (p.k === "c" || p.k === "w") {
    const size = p.size as Vec3;
    const bv = resolveBevel(p);
    const row: CompactRow =
      p.k === "c" ? [vec3(p.pos), vec3(size), mi, r4(bv)] : ["w", vec3(p.pos), vec3(size), mi, r4(bv)];
    row.push(...tailOf(rot, extra));
    return row;
  }
  if (p.k === "p") {
    return ["p", vec3(p.pos), r4(p.r ?? 0), r4(p.h ?? 0), mi, p.seg ?? ROW_KIND_SCHEMA.p.segments, r4(p.fil ?? ROW_KIND_SCHEMA.p.fillet), ...tailOf(rot, extra)];
  }
  if (p.k === "t") {
    // 第 6 槽是端部圆角（builder pipe.fillet 消费），不是壁厚。
    return ["t", vec3(p.pos), r4(p.r ?? 0), r4(p.len ?? 0), mi, p.seg ?? ROW_KIND_SCHEMA.t.segments, r4(p.fil ?? ROW_KIND_SCHEMA.t.fillet), ...tailOf(rot, extra)];
  }
  if (p.k === "l") {
    const profile = (p.profile ?? []) as [number, number][];
    const prof = profile.map((v): [number, number] => [r4(v[0]), r4(v[1])]);
    return ["l", vec3(p.pos), prof, mi, p.seg ?? ROW_KIND_SCHEMA.l.segments, p.refine ?? ROW_KIND_SCHEMA.l.refine, r4(p.thick ?? ROW_KIND_SCHEMA.l.thickness), ...tailOf(rot, extra)];
  }
  if (p.k === "x") {
    // 轮廓挤出：["x", pos, outline, mi, depth, bevel, rot?, extra?]
    const outline = ((p.outline ?? []) as [number, number][]).map((v): [number, number] => [r4(v[0]), r4(v[1])]);
    return ["x", vec3(p.pos), outline, mi, r4(p.depth ?? ROW_KIND_SCHEMA.x.depth), r4(p.bevel ?? ROW_KIND_SCHEMA.x.bevel), ...tailOf(rot, extra)];
  }
  if (p.k === "s") {
    // 扫掠：["s", pos, spine, radii, mi, sides, refine, thick, rot?, extra?]
    const spine = (p.spine ?? []).map(vec3);
    const radii = Array.isArray(p.radii) ? p.radii.map(r4) : r4(p.radii ?? 0.1);
    return ["s", vec3(p.pos), spine, radii, mi, p.sides ?? ROW_KIND_SCHEMA.s.sides, p.refine ?? ROW_KIND_SCHEMA.s.refine, r4(p.thick ?? ROW_KIND_SCHEMA.s.thickness), ...tailOf(rot, extra)];
  }
  if (p.k === "f") {
    // 地坪：["f", pos, size, mi, bevel, rot?, extra?]（槽位同墙 w，bevel 缺省 0.02）。
    const size = p.size as Vec3;
    return ["f", vec3(p.pos), vec3(size), mi, r4(resolveBevel(p)), ...tailOf(rot, extra)];
  }
  if (p.k === "n") {
    // 参数板：["n", pos, spine, sections, mi, sides, thickness, rot?, extra?]
    // sections 的数值叶按 r4 落行（编译期 {mul} 求值可能带浮点尾差，行字节必须稳定）。
    const spine = ((p.spine ?? []) as Vec3[]).map(vec3);
    const sections = roundLeaves(Array.isArray(p.sections) ? p.sections : []);
    return ["n", vec3(p.pos), spine, sections, mi, p.sides ?? ROW_KIND_SCHEMA.n.sides, r4(p.thick ?? ROW_KIND_SCHEMA.n.thickness), ...tailOf(rot, extra)];
  }
  if (p.k === "r") {
    // 垂条：["r", pos, from, mi, count, length, spread, depth, width, widthEnd, thickness, bend, waveCycles, waveAmplitude, sides, stations, rot?, extra?]
    const d = ROW_KIND_SCHEMA.r;
    return [
      "r", vec3(p.pos), vec3(p.from ?? [0, 0, 0]), mi,
      p.count ?? d.count, r4(p.length ?? d.length), r4(p.spread ?? d.spread), r4(p.depth ?? d.depth),
      r4(p.width ?? d.width), r4(p.widthEnd ?? d.widthEnd), r4(p.thick ?? d.thickness), r4(p.bend ?? d.bend),
      r4(p.waveCycles ?? d.waveCycles), r4(p.waveAmplitude ?? d.waveAmplitude),
      p.sides ?? d.sides, p.stations ?? d.stations,
      ...tailOf(rot, extra),
    ];
  }
  if (p.k === "q") {
    return ["q", vec3(p.pos), roundLeaves(p.loops ?? []), roundLeaves(p.bands ?? []), mi, r4(p.thick ?? ROW_KIND_SCHEMA.q.thickness), ...tailOf(rot, extra)];
  }
  if (p.k === "h") {
    return ["h", vec3(p.pos), roundLeaves(p.curves ?? []), roundLeaves(p.patches ?? []), roundLeaves(p.bands ?? []), mi, r4(p.thick ?? ROW_KIND_SCHEMA.h.thickness), ...tailOf(rot, extra)];
  }
  if (p.k === "g") {
    return ["g", vec3(p.pos), roundLeaves(p.map ?? {}), roundLeaves(p.holes ?? []), roundLeaves(p.uLines ?? []), roundLeaves(p.vLines ?? []), mi, p.nu ?? ROW_KIND_SCHEMA.g.nu, p.nv ?? ROW_KIND_SCHEMA.g.nv, r4(p.thick ?? ROW_KIND_SCHEMA.g.thickness), ...tailOf(rot, extra)];
  }
  if (p.k === "z") {
    const d = ROW_KIND_SCHEMA.z;
    return ["z", vec3(p.pos), roundLeaves(p.buckets ?? []), roundLeaves(p.parts ?? []), r4(p.crease ?? d.crease), roundLeaves(p.ao ?? d.ao), ...tailOf(rot, extra)];
  }
  return ["e", vec3(p.pos), vec3(p.size as Vec3), mi, p.seg ?? ROW_KIND_SCHEMA.e.segments, p.rings ?? ROW_KIND_SCHEMA.e.rings, ...tailOf(rot, extra)];
}

/**
 * ops.subdiv 级数（0 = 未开）。缺省值来自算子契约 `OPS_CONTRACTS`（`ir/contract/opsContracts.ts`）；
 * 越界值不放大三角数（合法性由 SceneBake readOps 显式报 `ops/param-invalid`）。
 */
export function subdivLevelsOf(ops: RowOpsSpec | undefined): number {
  const subdiv = ops?.subdiv;
  if (!subdiv) return 0;
  const levels = subdiv.levels ?? (opParamDefault("subdiv", "levels") as number);
  return Number.isInteger(levels) && levels >= 1 && levels <= SUBDIV_MAX_LEVELS ? levels : 0;
}

/**
 * 三角数（`ops` 为通用尾键：先按 kind 原口径算基础三角数 T0，再按 `OPS_CONTRACTS` 的固定语义顺序折算）。
 * 每个算子怎么改三角数只写在 `ir/contract/opsContracts.ts` 的 `triangleRule`（`subdiv`：T0 × 6 × 4^(L−1)；
 * `sweep`：取代输入几何，按 `2(S−1)R + 2(R+2H−2)`；`normals` 等属性类：不变），本函数不再特判任何算子。
 */
export function triOf(p: PartSpec): number {
  return opsTriangleCount(baseTriOf(p), p.ops, { polygonQuads: quadCageOf(p) });
}

/**
 * 生成器声明的多边形面笼面数 Q（仅四边面笼 kinds）：与 SceneBake 各生成器 `declareSurfaceFaces`
 * 写出的 quad 面数同口径；未知 / 混合面型返回 undefined（triOf 退回三角笼口径，不猜）。
 *   e 椭球：纬带 (rings−2) × segments 个 quad（两极是扇三角，不算）
 *   s 扫掠：(脊线点−1) × refine × sides（两端封口是扇三角）
 *   x 挤出：无 path → outline 边数；有 path → (站数−1) × R（R = 外环 + 孔环点数）
 *   n 布板：(采样站数−1) × sides（采样站数同 panelGeometry：clamp(max(sections.length,6),6,48)）
 */
export function quadCageOf(p: PartSpec): number | undefined {
  const clamp = (v: number, lo: number, hi: number): number => Math.max(lo, Math.min(hi, Math.round(v)));
  if (p.k === "e") {
    const seg = clamp(p.seg ?? ROW_KIND_SCHEMA.e.segments, 6, 128);
    const rings = clamp(p.rings ?? ROW_KIND_SCHEMA.e.rings, 3, 128);
    return seg * (rings - 2);
  }
  if (p.k === "s") {
    const pts = (p.spine ?? []).length;
    const sides = p.sides ?? ROW_KIND_SCHEMA.s.sides;
    const refine = p.refine ?? ROW_KIND_SCHEMA.s.refine;
    return pts >= 2 ? (pts - 1) * refine * sides : undefined;
  }
  if (p.k === "x") {
    const outline = p.outline ?? [];
    const n = outline.length;
    const path = Array.isArray(p.path) ? p.path : null;
    if (!path) return n >= 3 ? n : undefined;
    const holes = Array.isArray(p.holes) ? (p.holes as unknown[]) : [];
    const holePts = holes.reduce<number>((sum, ring) => sum + (Array.isArray(ring) ? ring.length : 0), 0);
    const R = n + holePts;
    // pathResample:"smooth" 时路径先向心 CR ×4（站数同步，与 opsContracts.sweepTrianglesOf 同源）。
    const stations =
      (p as { pathResample?: unknown }).pathResample === "smooth" ? (path.length - 1) * 4 + 1 : path.length;
    return path.length >= 2 && R >= 3 ? (stations - 1) * R : undefined;
  }
  if (p.k === "n") {
    const sections = Array.isArray(p.sections) ? p.sections.length : 0;
    const stations = clamp(Math.max(sections, 6), 6, 48);
    const sides = p.sides ?? ROW_KIND_SCHEMA.n.sides;
    return (stations - 1) * sides;
  }
  return undefined;
}

function baseTriOf(p: PartSpec): number {
  if (p.k === "c") {
    // 圆角盒三角口径与烘焙端一致：12 + 16s + 16s²（s=1→44, s=2→108, s=3→204, s=4→332）；bevel=0 退化为 12 三角直角盒
    if (resolveBevel(p) <= 0) return 12;
    const s = p.bs ?? ROW_KIND_SCHEMA.c.bevelSegments;
    const base = 12 + 16 * s + 16 * s * s;
    return resolveBulge(p) > 0 ? base + bulgeTriangleDelta(s) : base;
  }
  if (p.k === "w") {
    if (resolveBevel(p) <= 0) return 12;
    if (resolveBulge(p) > 0) return 96 + bulgeTriangleDelta(p.bs ?? ROW_KIND_SCHEMA.w.bevelSegments);
    return 96;
  }
  if (p.k === "p" || p.k === "t") return (p.seg ?? ROW_KIND_SCHEMA.p.segments) * 4 + 8;
  if (p.k === "l") {
    const n = (p.profile ?? []).length;
    const seg = p.seg ?? ROW_KIND_SCHEMA.l.segments;
    const refine = p.refine ?? ROW_KIND_SCHEMA.l.refine;
    return (n - 1) * seg * 2 * (refine + 1) + seg * 2;
  }
  if (p.k === "x") {
    // 无 path：盖面 2*(n-2) + 侧壁 2n；与烘焙端 ear-clip 之后的三角数一致（老 x 行口径不变）。
    // 有 path（P1-1 profileSweep）：2*(S-1)*R + 2*(R + 2H - 2)，见 rowSchema.ts EXTRUDE_EXTRA 头注。
    const n = (p.outline ?? []).length;
    const path = Array.isArray(p.path) ? p.path : null;
    if (!path) return Math.max(0, 2 * (n - 2)) + 2 * n;
    const holes = Array.isArray(p.holes) ? (p.holes as unknown[]) : [];
    const holePts = holes.reduce<number>((sum, ring) => sum + (Array.isArray(ring) ? ring.length : 0), 0);
    const R = n + holePts;
    const S = path.length;
    if (S < 2 || R < 3) return 0;
    return 2 * (S - 1) * R + 2 * (R + 2 * holes.length - 2);
  }
  if (p.k === "s") {
    // 站数 = (脊线点-1)*refine+1；侧壁每段 sides*2，两端各一个 sides 三角的封口扇
    const pts = (p.spine ?? []).length;
    const sides = p.sides ?? ROW_KIND_SCHEMA.s.sides;
    const refine = p.refine ?? ROW_KIND_SCHEMA.s.refine;
    return (pts - 1) * refine * sides * 2 + 2 * sides;
  }
  if (p.k === "f") {
    // floor 与 box 共用圆角盒烘焙器，三角口径与 c 一致（含鼓腹增面）。
    if (resolveBevel(p) <= 0) return 12;
    const s = p.bs ?? ROW_KIND_SCHEMA.f.bevelSegments;
    const base = 12 + 16 * s + 16 * s * s;
    return resolveBulge(p) > 0 ? base + bulgeTriangleDelta(s) : base;
  }
  if (p.k === "n") {
    const sections = Array.isArray(p.sections) ? p.sections.length : 2;
    const sides = p.sides ?? ROW_KIND_SCHEMA.n.sides;
    return Math.max(24, (sections - 1) * sides * 2);
  }
  if (p.k === "r") {
    const d = ROW_KIND_SCHEMA.r;
    return Math.max(24, (p.count ?? d.count) * (p.stations ?? d.stations) * (p.sides ?? d.sides) * 4);
  }
  if (p.k === "q" || p.k === "h") return 256;
  if (p.k === "g") {
    const nu = p.nu ?? ROW_KIND_SCHEMA.g.nu;
    const nv = p.nv ?? ROW_KIND_SCHEMA.g.nv;
    return nu * nv * 2 * ((p.thick ?? 0) > 0 ? 2 : 1);
  }
  if (p.k === "z") {
    // 多实体装配：按每个 part 的 op 估算，repeat 按 count 乘开（预算不能只看模板条数）。
    const partsArr = Array.isArray(p.parts) ? (p.parts as Record<string, unknown>[]) : [];
    let total = 0;
    for (const part of partsArr) {
      const rep = part.repeat as { count?: unknown } | undefined;
      const mult = rep ? Math.max(1, Math.round(Number(rep.count) || 1)) : 1;
      const op = String(part.op ?? "box");
      let one = 12;
      if (op === "box" && Number(part.radius ?? 0) > 0) {
        const s = Math.max(1, Math.round(Number(part.segments ?? 2)));
        one = 12 + 16 * s + 16 * s * s;
        if (Number(part.bulge ?? 0) > 0) one += bulgeTriangleDelta(s);
      } else if (op === "cyl") {
        one = 4 * Math.max(3, Math.round(Number(part.segments ?? 12))) + 8;
      } else if (op === "loft" || op === "extrude" || op === "revolve") {
        one = 64;
      }
      total += one * mult;
    }
    return Math.max(12, total);
  }
  const seg = p.seg ?? ROW_KIND_SCHEMA.e.segments;
  const rings = p.rings ?? ROW_KIND_SCHEMA.e.rings;
  return seg * rings * 2;
}

export function paramDefaults(group: PropGroup): ParamValues {
  const out: ParamValues = {};
  for (const d of group.params) out[d.name] = d.default;
  return out;
}

export function assertParams(groupName: string, group: PropGroup, values: ParamValues): void {
  const decl = new Map(group.params.map((d) => [d.name, d]));
  for (const key of Object.keys(values)) {
    if (!decl.has(key)) throw new Error(`archetype/unknown-param: ${groupName} 未声明参数 ${key}`);
  }
  for (const d of group.params) {
    const v = values[d.name] ?? d.default;
    if (d.type === "number") {
      if (typeof v !== "number" || !Number.isFinite(v)) {
        throw new Error(`archetype/param-type: ${groupName}.${d.name} 需为数字，收到 ${String(v)}`);
      }
      if (d.min !== undefined && v < d.min) throw new Error(`archetype/param-out-of-range: ${groupName}.${d.name}=${v} < ${d.min}`);
      if (d.max !== undefined && v > d.max) throw new Error(`archetype/param-out-of-range: ${groupName}.${d.name}=${v} > ${d.max}`);
    } else if (d.type === "enum") {
      if (!d.values?.includes(String(v))) {
        throw new Error(`archetype/param-out-of-range: ${groupName}.${d.name}=${String(v)} 不在 [${d.values?.join(", ")}]`);
      }
    } else if (typeof v !== "boolean") {
      throw new Error(`archetype/param-type: ${groupName}.${d.name} 需为布尔`);
    }
  }
}

export interface RecipeOptions {
  seed: number;
  coverage?: number;
  views?: string[];
}

/**
 * 三角预算：**由几何自身推导，不设全局上限**。
 *
 * 旧口径是 `min(20000, …)`：上限本意是拦住失控模型，但它把"高质量档"也一并钉死，
 * 想提密度只能往配方里塞与平台相关的字段（`detail` / `cap`），一塞就破坏"配方字节可反推"。
 * 现在预算只跟 `tris` 走——几何多密，预算同比放大，配方里不再出现任何"档位"概念；
 * 失控保护交给出口告警（`SOFT_TRI_LIMIT`），由人决定，而不是被静默截断。
 */
export const SOFT_TRI_LIMIT = 120000;
// 轮子细节档：0=12 边平胎 / 1=16 边+胎纹+螺栓 / 2=24 边+气门嘴+毂盖。
export const WHEEL_DETAIL: DetailLevel = 2;

/**
 * 圆角细分档：由零件"最小边"决定，全库不再一律 2 段。
 * 大块体（车厢、罐体、机身、混凝土块）只有 3–4 段才读得出曲面，薄片（板、栅条、玻璃）1 段就够。
 * 这是形状参数的一部分，不是平台档位——所以写进行里（`extra.bs`），烘什么就是什么。
 */
export function bevelSegmentsFor(minSide: number): 1 | 2 | 3 | 4 {
  if (minSide >= 0.6) return 4;
  if (minSide >= 0.25) return 3;
  if (minSide >= 0.08) return 2;
  return 1;
}

/**
 * 圆角比例档位：`br:"auto"` 的取值表，全库只有这一份。
 *
 * 阈值刻意与 `bevelSegmentsFor` 的尺寸断点对齐（1.5 / 0.6 / 0.25 / 0.08 m）：
 * 半径与段数必须在同一处分档，否则会出现"4 段圆角包着 1 mm 的边"——
 * 段数给了曲面预算，半径却撑不出曲面，读起来只是一条浅浅的倒角。
 *
 * 取值依据（换算成绝对半径看更直观）：
 *   最小边 < 0.08 m  6%  → 2 cm 型材得 1.2 mm   （型材棱边，够亮一条边光）
 *   0.08–0.25 m      5%  → 10 cm 板得 5 mm
 *   0.25–0.6 m      3.5%→ 40 cm 柜体得 14 mm
 *   0.6–1.5 m       2.5%→ 1 m 箱体得 25 mm
 *   ≥ 1.5 m          2%  → 2.7 m 墙板得 54 mm
 * 高宽比再大也不超过 resolveBevel 的 20% 钳制，所以极端细条不会自交。
 */
export function bevelRatioFor(minSide: number): number {
  if (minSide >= 1.5) return 0.02;
  if (minSide >= 0.6) return 0.025;
  if (minSide >= 0.25) return 0.035;
  if (minSide >= 0.08) return 0.05;
  return 0.06;
}

/** c/w 件的默认圆角段数（toRow / triOf / infer 共用，避免三处各写一个默认值）。 */
export function defaultBevelSegments(p: PartSpec): number {
  const size = (p.size as Vec3 | undefined) ?? [0, 0, 0];
  const minSide = Math.min(...size.map(Math.abs));
  return resolveBevel(p) > 0 ? bevelSegmentsFor(minSide) : 2;
}

export function budgetOf(tris: number): number {
  return Math.max(2000, Math.ceil(tris * 2.2) + 600);
}

export function buildPropRecipe(
  groupName: string,
  group: PropGroup,
  params: ParamValues,
  opts: RecipeOptions,
): CompactRecipe {
  const merged = { ...paramDefaults(group), ...params };
  assertParams(groupName, group, merged);
  const built = group.build(merged);
  // 基础组件组合：构建器仍写退化轮（圆柱），装载了组件库时在这里统一换成
  // tireWheel / wheelSmall 实例，保证"配方字节"与"运行期变体"走同一条路径。
  // 组件密度由框架常量统一给定，不写进配方：WHEEL_DETAIL 是"轮子细节档"的唯一真源，
  // 生成器（经 kit 的 expandWheels）与运行期构建都读它，避免配方里再塞 wheelDetail 之类的档位钩子。
  const parts = composeWheelParts(built, { detail: WHEEL_DETAIL }).parts;
  const names: string[] = [];
  for (const p of parts) if (!names.includes(p.mat)) names.push(p.mat);
  const rows = parts.map((p) => toRow(p, names.indexOf(p.mat)));
  const materials = names.map((name) => {
    const m = MATERIALS[name];
    if (!m) throw new Error(`archetype/unknown-material: ${groupName} 引用未登记材质 ${name}`);
    const row: CompactMaterialRow = [m.id, m.color, r4(m.rough), r4(m.metal), m.surface];
    if (m.emissive) row.push(m.emissive);
    // 声明式尾段：family / optical 随行透传（有 emissive 时占第 7 位，无时占第 6 位）。
    if (m.family !== undefined || m.optical !== undefined) {
      row.push({
        ...(m.family !== undefined ? { family: m.family } : {}),
        ...(m.optical !== undefined ? { optical: m.optical } : {}),
      });
    }
    return row;
  });
  const tris = parts.reduce((sum, p) => sum + triOf(p), 0);
  const maxMeshes = Math.min(400, parts.length + 8);
  const coverage = opts.coverage ?? group.coverage;
  const views = opts.views ?? group.views;
  const budget: CompactBudget = views
    ? { maxTriangles: budgetOf(tris), maxMeshes, preview: { minCoverage: coverage, views } }
    : [budgetOf(tris), maxMeshes, coverage];
  return { seed: opts.seed, parts: rows, materials, budget };
}



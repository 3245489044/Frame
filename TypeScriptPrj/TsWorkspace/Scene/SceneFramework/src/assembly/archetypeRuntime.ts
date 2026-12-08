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

export interface MaterialDef {
  id: string;
  color: Vec3;
  rough: number;
  metal: number;
  surface: number;
  emissive?: Vec3;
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
  glass: { id: "m_glass", color: [0.28, 0.36, 0.38], rough: 0.18, metal: 0.2, surface: 2 },
  glassDark: { id: "m_glass_dark", color: [0.07, 0.11, 0.13], rough: 0.06, metal: 0.5, surface: 2 },
  plasticGreen: { id: "m_plastic_green", color: [0.12, 0.3, 0.2], rough: 0.6, metal: 0.05, surface: 3 },
  plasticBlue: { id: "m_plastic_blue", color: [0.1, 0.22, 0.4], rough: 0.6, metal: 0.05, surface: 3 },
  plasticGrey: { id: "m_plastic_grey", color: [0.4, 0.42, 0.42], rough: 0.65, metal: 0.05, surface: 3 },
  lampRed: { id: "m_lamp_red", color: [0.8, 0.08, 0.03], rough: 0.4, metal: 0.1, surface: 3, emissive: [1, 0.15, 0.05] },
  lampWhite: { id: "m_lamp_white", color: [0.85, 0.85, 0.78], rough: 0.4, metal: 0.05, surface: 3, emissive: [1, 0.95, 0.8] },
  charcoal: { id: "m_charcoal", color: [0.09, 0.08, 0.075], rough: 0.9, metal: 0.1, surface: 1 },
  water: { id: "m_water", color: [0.1, 0.18, 0.21], rough: 0.12, metal: 0.15, surface: 2 },
};

/** 零件类型：c 盒 / w 墙板 / p 柱 / t 管 / l 旋成 / e 椭球 */
export type PartKind = "c" | "w" | "p" | "t" | "l" | "e";

export interface PartSpec {
  k: PartKind;
  /** 零件中心（不是最小角） */
  pos: Vec3;
  mat: string;
  /** 全尺寸（c/w/e） */
  size?: Vec3;
  bevel?: number;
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
  fil?: number;
  thick?: number;
  /** 旋成：剖面 [半径, 轴向] */
  profile?: [number, number][];
  refine?: number;
  rings?: number;
  /** 弧度 */
  rot?: Vec3;
}

export type CompactRow = Array<number | string | object | null>;
export type CompactMaterialRow = [string, Vec3, number, number, number] | [string, Vec3, number, number, number, Vec3];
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

export const r4 = (v: number): number => Math.round(v * 10000) / 10000;
export const vec3 = (v: Vec3): Vec3 => [r4(v[0]), r4(v[1]), r4(v[2])];

export function toRow(p: PartSpec, mi: number): CompactRow {
  const rot = p.rot ? vec3(p.rot) : undefined;
  if (p.k === "c" || p.k === "w") {
    const size = p.size as Vec3;
    const bv = Math.min(p.bevel ?? (p.k === "w" ? 0.008 : 0.012), Math.min(...size.map(Math.abs)) * 0.2);
    // 默认 bevelSegments 必须与烘焙端（decodePart → 内容层 builder）一致，否则"不写 bs"在两头读成不同值：
    // Frame 曾按 4 估三角、烘焙按 2 建几何，预算与实物长期对不上。口径统一为 DEFAULT_BEVEL_SEGMENTS = 2。
    const extra = p.bs !== undefined && p.bs !== 2 ? { bs: p.bs } : undefined;
    // 尾槽字段（bl / w）必须有自己的一格：先占 rot（0 = 无旋转），再占 extra（{} = 无 bs）。
    // 否则 bs 取默认 4（不写 extra）时，尾槽会顶到 rot 那一格，烘焙端把对象当旋转读数直接报错。
    const needsTail = p.bl !== undefined || p.warp !== undefined;
    const row: CompactRow =
      p.k === "c" ? [vec3(p.pos), vec3(size), mi, r4(bv)] : ["w", vec3(p.pos), vec3(size), mi, r4(bv)];
    if (rot || extra || needsTail) row.push(rot ?? 0);
    if (extra || needsTail) row.push(extra ?? {});
    if (p.bl !== undefined) {
      const tail = row[row.length - 1];
      row[row.length - 1] = { ...(tail && typeof tail === "object" && !Array.isArray(tail) ? tail : {}), bl: r4(p.bl) };
    }
    if (p.warp !== undefined) {
      const tail = row[row.length - 1];
      row[row.length - 1] = { ...(tail && typeof tail === "object" && !Array.isArray(tail) ? tail : {}), w: p.warp };
    }
    return row;
  }
  if (p.k === "p") {
    return ["p", vec3(p.pos), r4(p.r ?? 0), r4(p.h ?? 0), mi, p.seg ?? 14, r4(p.fil ?? 0), ...(rot ? [rot] : [])];
  }
  if (p.k === "t") {
    return ["t", vec3(p.pos), r4(p.r ?? 0), r4(p.len ?? 0), mi, p.seg ?? 14, r4(p.thick ?? 0), ...(rot ? [rot] : [])];
  }
  if (p.k === "l") {
    const profile = (p.profile ?? []) as [number, number][];
    const prof = profile.map((v): [number, number] => [r4(v[0]), r4(v[1])]);
    return ["l", vec3(p.pos), prof, mi, p.seg ?? 20, p.refine ?? 1, r4(p.thick ?? 0), ...(rot ? [rot] : [])];
  }
  return ["e", vec3(p.pos), vec3(p.size as Vec3), mi, p.seg ?? 14, p.rings ?? 8, ...(rot ? [rot] : [])];
}

export function triOf(p: PartSpec): number {
  if (p.k === "c") {
    // 圆角盒三角口径与烘焙端一致：12 + 16s + 16s²（s=1→44, s=2→108, s=4→332）；bevel=0 退化为 12 三角直角盒
    if ((p.bevel ?? 0.012) <= 0) return 12;
    const s = p.bs ?? 2;
    return 12 + 16 * s + 16 * s * s;
  }
  if (p.k === "w") return (p.bevel ?? 0.008) > 0 ? 96 : 12;
  if (p.k === "p" || p.k === "t") return (p.seg ?? 14) * 4 + 8;
  if (p.k === "l") {
    const n = (p.profile ?? []).length;
    const seg = p.seg ?? 20;
    const refine = p.refine ?? 1;
    return (n - 1) * seg * 2 * (refine + 1) + seg * 2;
  }
  const seg = p.seg ?? 14;
  const rings = p.rings ?? 8;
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
  // 密度不再由配方里的档位字段（meta.wheelDetail）指定，而是按几何预算自动爬升：
  // 依次试 detail 0→2，取总三角仍在 SOFT_TRI_LIMIT 以内的最高档。确定性、可反推，
  // 烘焙端走同一函数，因此不会出现"配方说 1 档、实物是 0 档"的双源漂移。
  let parts = composeWheelParts(built, { detail: 0 }).parts;
  for (const d of [1, 2] as DetailLevel[]) {
    const cand = composeWheelParts(built, { detail: d }).parts;
    if (cand.reduce((sum, p) => sum + triOf(p), 0) <= SOFT_TRI_LIMIT) parts = cand;
  }
  const names: string[] = [];
  for (const p of parts) if (!names.includes(p.mat)) names.push(p.mat);
  const rows = parts.map((p) => toRow(p, names.indexOf(p.mat)));
  const materials = names.map((name) => {
    const m = MATERIALS[name];
    if (!m) throw new Error(`archetype/unknown-material: ${groupName} 引用未登记材质 ${name}`);
    const row: CompactMaterialRow = [m.id, m.color, r4(m.rough), r4(m.metal), m.surface];
    if (m.emissive) row.push(m.emissive);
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

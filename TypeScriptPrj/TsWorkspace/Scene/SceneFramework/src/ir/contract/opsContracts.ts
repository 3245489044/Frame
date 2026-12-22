/**
 * 通用算子栈 `ops` 的契约真源（B0-1 · OperatorSchema 单源）。
 *
 * `ops` 与行码正交（所有行码共享同一个尾槽键 `ops`），所以它的契约不挂在
 * `rowContracts.ts` 的任一 RowContract 上，而是单独一张表 `OPS_CONTRACTS`。
 * 本文件是以下事实的**唯一**来源：
 *   1. 算子清单与**固定语义顺序**（数组序 = 执行序，不由声明顺序决定）；
 *   2. 每个算子的参数名 / 类型 / 缺省 / 取值范围（`params`）；
 *   3. 每个算子对三角数的影响（`triangleRule`）—— Frame `triOf` 走 `opsTriangleCount` 统一放大，
 *      不再在 `archetypeRuntime.ts` 里特判 `subdiv.levels`。
 *
 * 消费方：
 *   - SceneBake `bake/ops/ops.ts`：`OPS_IDS` 由本表派生；`readOps` 按表逐算子分发 reader；
 *     `applyOpsDecl` 按表序调用实现；参数缺省从 `params[].default` 读。
 *   - SceneFramework `assembly/archetypeRuntime.ts::triOf`：`opsTriangleCount(base, p.ops)`。
 *   - Mudules 纯 JS 镜像（`renderOpsMirror()` → `decl-prop/src/contract/ops.generated.mjs`）。
 *
 * 新增一个算子 = 本表追加一项（id / stage / triangleRule / params）+ SceneBake
 * `bake/ops/ops.ts` 的实现表 `OP_IMPLS` 登记一项（`read` + `apply`）。
 * 不需要再改 Frame `triOf` / `archetypeInfer` / `compact.decodePart` / `paramAudit`。
 *
 * 三角数规则（`triangleRule`）：
 *   - `"none"`：纯着色 / 属性类算子（如 `normals`），三角数不变；
 *   - 函数 `(base, decl) => number`：按声明换算；`sweep` 为「生成式」——取代输入几何，
 *     三角数只由声明决定（`base` 不参与），与 `x.path` 同一公式：`2(S−1)R + 2(R+2H−2)`。
 */

/** 固定语义顺序：生成式 → 细分 → 倒角 → 剖切 → 变形 → 贴合 → 位移 → 加厚 → 分片 → 镜像 → 法线 → UV。 */
export const OP_STAGE_ORDER = [
  "generate",
  "subdivide",
  "bevel",
  "cut",
  "deform",
  "conform",
  "displace",
  "solidify",
  "plates",
  "mirror",
  "normals",
  "uv",
] as const;

export type OpStage = (typeof OP_STAGE_ORDER)[number];

export interface OpParamContract {
  readonly name: string;
  readonly type:
    | "int"
    | "number"
    | "angle"
    | "enum"
    | "boolean"
    | "number|boolean"
    | "object"
    | "points"
    | "table"
    | "string|points";
  readonly default?: unknown;
  readonly domain?: string;
  readonly required?: boolean;
}

export type OpTriangleRule = "none" | ((base: number, decl: Readonly<Record<string, unknown>>, ctx?: OpTriangleContext) => number);

export interface OpContract {
  readonly id: string;
  readonly stage: OpStage;
  readonly triangleRule: OpTriangleRule;
  readonly params: readonly OpParamContract[];
}

/** ops.subdiv 细分级数上下界（与 `bake/topology/subdiv.ts` 共用同一组常量）。 */
export const SUBDIV_MAX_LEVELS = 3;
export const SUBDIV_DEFAULT_LEVELS = 1;
export const SUBDIV_DEFAULT_BOUNDARY = "edge" as const;
/** ops.subdiv 输入笼口径：缺省 triangle（老路径，逐字节不变）；polygon 读生成器的多边形面声明（真 quad 笼）。 */
export const SUBDIV_DEFAULT_CAGE = "triangle" as const;

/**
 * ops.normals：autoSmooth 缺省角度（度）；二面角 ≥ 该值的边切硬边（Blender Auto Smooth 语义）。
 *
 * 单一真源（W5）：几何门禁 `QUALITY_GATE.hardEdgeDegrees` 直接引用本常量。若两处取值不同，
 * 二面角落 [hardEdgeDegrees, autoSmooth) 的边会被门禁记为 hardEdgeUnsplit，而算子按光滑处理不拆点。
 */
export const NORMALS_DEFAULT_AUTO_SMOOTH = 30;
/** ops.normals 权重对比 / 防抖阈值 / 显式 sharp 保留（S2 法线 2.0）。 */
export const NORMALS_DEFAULT_MODE = "areaAngle" as const;
export const NORMALS_DEFAULT_WEIGHT = 50;
export const NORMALS_DEFAULT_THRESHOLD = 0;
export const NORMALS_DEFAULT_KEEP_SHARP = true;

/** ops.bevel：缺省参数（B1-1）。`angle` = 二面角 ≥ 该值的内部边才倒角（Blender Bevel Modifier 的 Angle Limit）。 */
export const BEVEL_DEFAULT_SEGMENTS = 1;
export const BEVEL_DEFAULT_ANGLE = 30;
export const BEVEL_DEFAULT_CLAMP_OVERLAP = true;
export const BEVEL_MAX_SEGMENTS = 8;
/** ops.bevel 三角数估算系数：每条边条带 2·segments 三角 + 顶点帽 ≈ 同量级，取保守上限 `T·(1 + 6·segments)`。 */
export function bevelTrianglesOf(baseTriangles: number, segments: unknown): number {
  const s = typeof segments === "number" && Number.isInteger(segments) && segments >= 1 && segments <= BEVEL_MAX_SEGMENTS
    ? segments
    : BEVEL_DEFAULT_SEGMENTS;
  return Math.ceil(baseTriangles * (1 + 6 * s));
}

/** ops.cut：缺省保留侧（平面法线正侧）。`both` 两侧各自封口后同件输出。 */
export const CUT_DEFAULT_KEEP = "positive" as const;
export const CUT_DEFAULT_CAP = true;
/** ops.cut 三角数估算（保守上限）：切开每三角最多 +1，封口约 = 截交线环数扇面（按 √T 量级估）。 */
export function cutTrianglesOf(baseTriangles: number, keep: unknown): number {
  const sides = keep === "both" ? 2 : 1;
  return Math.ceil(baseTriangles * 2 * sides + 8 * sides);
}

/** 多边形（quad）笼 CC 口径：Q 个四边面经 L 级 → 每面 4^L 个 quad → 三角数 = Q × 2 × 4^L。 */
export function subdivPolygonTrianglesOf(quadCount: number, levels: unknown): number {
  const l = levels === undefined || levels === null ? SUBDIV_DEFAULT_LEVELS : levels;
  if (typeof l !== "number" || !Number.isInteger(l) || l < 1 || l > SUBDIV_MAX_LEVELS) return quadCount * 2;
  return quadCount * 2 * 4 ** l;
}

/** 三角笼 CC 口径：T0 → T0 × 6 × 4^(L−1)。越界 / 非整数不放大（合法性由 SceneBake readOps 报错）。 */
export function subdivTrianglesOf(baseTriangles: number, levels: unknown): number {
  const l = levels === undefined || levels === null ? SUBDIV_DEFAULT_LEVELS : levels;
  if (typeof l !== "number" || !Number.isInteger(l) || l < 1 || l > SUBDIV_MAX_LEVELS) return baseTriangles;
  return baseTriangles * 6 * 4 ** (l - 1);
}

/**
 * 生成式 `ops.sweep` 的三角数：R = 外环点数（`profile:"rect"` 记 4）+ Σ 孔环点数；H = 孔环数；
 * S = `path` 站数（不重采样）；`total = 2(S−1)R + 2(R + 2H − 2)`（与 `x.path` 同式）。
 * 声明不完整（缺 path / profile）返回 null —— 调用方回退到输入 base，合法性由 readOps 报。
 */
export function sweepTrianglesOf(decl: Readonly<Record<string, unknown>>): number | null {
  const path = decl["path"];
  if (!Array.isArray(path) || path.length < 2) return null;
  const profile = decl["profile"];
  let ring = 0;
  if (profile === "rect") ring = 4;
  else if (Array.isArray(profile) && profile.length >= 3) ring = profile.length;
  else return null;
  let holes = 0;
  const holeRings = decl["holes"];
  if (Array.isArray(holeRings)) {
    for (const hole of holeRings) {
      if (Array.isArray(hole) && hole.length >= 3) {
        ring += hole.length;
        holes += 1;
      }
    }
  }
  // pathResample:"smooth"：向心 CR 路径细分 ×4（与 SceneBake `SWEEP_PATH_SMOOTH_FACTOR` 同源）。
  const stations = decl["pathResample"] === "smooth" ? (path.length - 1) * 4 + 1 : path.length;
  return 2 * (stations - 1) * ring + 2 * (ring + 2 * holes - 2);
}

/** 三角数折算上下文：`polygonQuads` = 该件的真四边面笼面数（cage:"polygon" 时 subdiv 用）。 */
export interface OpTriangleContext {
  readonly polygonQuads?: number;
}

/** 通用算子契约表（数组序 = 固定语义顺序）。 */
export const OPS_CONTRACTS: readonly OpContract[] = Object.freeze([
  Object.freeze({
    id: "sweep",
    stage: "generate" as OpStage,
    triangleRule: (_base: number, decl: Readonly<Record<string, unknown>>) => sweepTrianglesOf(decl) ?? _base,
    params: Object.freeze([
      Object.freeze({ name: "path", type: "points" as const, required: true, domain: "[[x,y,z],…] 至少 2 站（不重采样）" }),
      Object.freeze({ name: "profile", type: "string|points" as const, required: true, domain: '"rect" 或 [[x,y],…] 至少 3 点（闭合外环）' }),
      Object.freeze({ name: "width", type: "number" as const, domain: "(0, 400]；profile=rect 必填（沿 u）" }),
      Object.freeze({ name: "height", type: "number" as const, domain: "(0, 400]；profile=rect 必填（沿 v）" }),
      Object.freeze({ name: "holes", type: "points" as const, domain: "[[ [x,y],… ], …] 孔环列表" }),
      Object.freeze({ name: "scale", type: "table" as const, domain: "[[t,s],…] t 非降序，s>0" }),
      Object.freeze({ name: "twist", type: "table" as const, domain: "[[t,度],…] t 非降序" }),
      Object.freeze({ name: "pathResample", type: "enum" as const, domain: '"none" | "smooth"（缺省 none；smooth = 向心 CR ×4，站数 S=(path−1)×4+1）' }),
    ]),
  }),
  Object.freeze({
    id: "subdiv",
    stage: "subdivide" as OpStage,
    triangleRule: (base: number, decl: Readonly<Record<string, unknown>>, ctx?: OpTriangleContext) => {
      if (decl["cage"] === "polygon" && typeof ctx?.polygonQuads === "number" && ctx.polygonQuads > 0) {
        return subdivPolygonTrianglesOf(ctx.polygonQuads, decl["levels"]);
      }
      return subdivTrianglesOf(base, decl["levels"]);
    },
    params: Object.freeze([
      Object.freeze({ name: "levels", type: "int" as const, default: SUBDIV_DEFAULT_LEVELS, domain: `1..${SUBDIV_MAX_LEVELS}` }),
      Object.freeze({ name: "boundary", type: "enum" as const, default: SUBDIV_DEFAULT_BOUNDARY, domain: '"edge" | "corner"' }),
      Object.freeze({ name: "cage", type: "enum" as const, default: SUBDIV_DEFAULT_CAGE, domain: '"triangle" | "polygon"' }),
      Object.freeze({ name: "crease", type: "object" as const, domain: "{ angle?: (0,180], edges?: 非负整数[] }" }),
    ]),
  }),
  Object.freeze({
    id: "bevel",
    stage: "bevel" as OpStage,
    // 三角数按结构化上限估算（approx）：真实条带/顶点帽数取决于网格拓扑（E_hard / V），声明里算不出精确值。
    triangleRule: (base: number, decl: Readonly<Record<string, unknown>>) => bevelTrianglesOf(base, decl["segments"]),
    params: Object.freeze([
      Object.freeze({ name: "width", type: "number" as const, required: true, domain: "(0, 10] 米；clampOverlap=true 时按面内切半径钳制" }),
      Object.freeze({ name: "segments", type: "int" as const, default: BEVEL_DEFAULT_SEGMENTS, domain: `1..${BEVEL_MAX_SEGMENTS}` }),
      Object.freeze({ name: "angle", type: "angle" as const, default: BEVEL_DEFAULT_ANGLE, domain: "(0, 180] 度；二面角 ≥ 该值的内部边倒角" }),
      Object.freeze({ name: "clampOverlap", type: "boolean" as const, default: BEVEL_DEFAULT_CLAMP_OVERLAP, domain: "true = 防自交（超限时自动收窄 width）" }),
    ]),
  }),
  Object.freeze({
    id: "cut",
    stage: "cut" as OpStage,
    triangleRule: (base: number, decl: Readonly<Record<string, unknown>>) => cutTrianglesOf(base, decl["keep"]),
    params: Object.freeze([
      Object.freeze({ name: "plane", type: "object" as const, required: true, domain: "{ point:[x,y,z], normal:[x,y,z] }（法线非零，会被归一化）" }),
      Object.freeze({ name: "keep", type: "enum" as const, default: CUT_DEFAULT_KEEP, domain: '"positive" | "negative" | "both"' }),
      Object.freeze({ name: "cap", type: "boolean" as const, default: CUT_DEFAULT_CAP, domain: "true = 截交面封口（水密）" }),
    ]),
  }),
  Object.freeze({
    id: "deform",
    stage: "deform" as OpStage,
    triangleRule: "none" as OpTriangleRule,
    params: Object.freeze([
      Object.freeze({ name: "bend", type: "object" as const, domain: "{ angle: 度, axis?: \"x\"|\"y\"|\"z\"（缺省 \"y\"）, toward?: \"x\"|\"y\"|\"z\" }（圆弧等长弯折）" }),
      Object.freeze({ name: "twist", type: "object" as const, domain: "{ angle: 度, axis?: \"x\"|\"y\"|\"z\"（缺省 \"y\"）}（绕轴线性扭转）" }),
    ]),
  }),
  Object.freeze({
    id: "conform",
    stage: "conform" as OpStage,
    triangleRule: "none" as OpTriangleRule,
    params: Object.freeze([
      Object.freeze({ name: "target", type: "object" as const, required: true, domain: "{ type:\"plane\", point, normal } | { type:\"cylinder\", center?, axis?, radius } | { type:\"lathe\", axis?, profile:[[r, t],…] }" }),
      Object.freeze({ name: "offset", type: "number" as const, default: 0, domain: "[0, 10] 米（沿目标面外法线的抬升）" }),
      Object.freeze({ name: "mode", type: "enum" as const, default: "project", domain: '"project"（全部顶点贴到 offset 面）| "outward"（仅把凹进去的顶点顶出来）' }),
    ]),
  }),
  Object.freeze({
    id: "displace",
    stage: "displace" as OpStage,
    triangleRule: "none" as OpTriangleRule,
    params: Object.freeze([
      Object.freeze({ name: "ripple", type: "object" as const, domain: "{ amplitude: (0,1], cycles: 1..48, phase?: 0..1 }（沿法线正弦位移，相位取 uv.x）" }),
      Object.freeze({ name: "noise", type: "object" as const, domain: "{ amplitude: (0,1], freq: (0,64] 周期/米, octaves: 1..3, seed?: int }（复用材质图 noise3d 内核 fbm3）" }),
    ]),
  }),
  Object.freeze({
    id: "normals",
    stage: "normals" as OpStage,
    triangleRule: "none" as OpTriangleRule,
    params: Object.freeze([
      Object.freeze({
        name: "autoSmooth",
        type: "number|boolean" as const,
        default: NORMALS_DEFAULT_AUTO_SMOOTH,
        domain: "false = 不按角度切硬边（沿用输入边属性）；数字 ∈ (0,180] = 二面角 ≥ 该值的边切硬边",
      }),
      Object.freeze({ name: "weighted", type: "boolean" as const, default: true, domain: "true = 面积×角加权（旧口径，等价 mode=areaAngle）；false = 面积加权（mode=area）；mode 存在时被覆盖" }),
      Object.freeze({ name: "mode", type: "enum" as const, domain: '"area" | "angle" | "areaAngle" | "uniform"（缺省按 weighted 派生）' }),
      Object.freeze({ name: "weight", type: "number" as const, default: NORMALS_DEFAULT_WEIGHT, domain: "[0,100]，50 = 中性（gain = 2^((weight−50)/50)）" }),
      Object.freeze({ name: "threshold", type: "number" as const, default: NORMALS_DEFAULT_THRESHOLD, domain: "[0,1]，组内权重差 < threshold 视为相等（防抖）" }),
      Object.freeze({ name: "keepSharp", type: "boolean" as const, default: NORMALS_DEFAULT_KEEP_SHARP, domain: "true = 显式 sharp/crease 边永不抹平" }),
    ]),
  }),
]);

/** 已开放算子 id（固定语义顺序）。 */
export function opsIds(): readonly string[] {
  return OPS_CONTRACTS.map((contract) => contract.id);
}

/** 按 id 取契约；未知返回 undefined。 */
export function opContractOf(id: string): OpContract | undefined {
  return OPS_CONTRACTS.find((contract) => contract.id === id);
}

/** 取某算子某参数的缺省（未声明该缺省返回 undefined）。 */
export function opParamDefault(id: string, name: string): unknown {
  return opContractOf(id)?.params.find((param) => param.name === name)?.default;
}

/** 取某算子参数缺省的浅拷贝对象（用于 reader 初始化）。 */
export function opDefaultsOf(id: string): Record<string, unknown> {
  const out: Record<string, unknown> = {};
  for (const param of opContractOf(id)?.params ?? []) {
    if (param.default !== undefined) out[param.name] = param.default;
  }
  return out;
}

const isPlainRecord = (value: unknown): value is Record<string, unknown> =>
  typeof value === "object" && value !== null && !Array.isArray(value);

/**
 * 按固定语义顺序把声明的 `ops` 折算成三角数（Frame `triOf` 的唯一算法）。
 * 未声明的算子跳过；非对象 / 缺省（undefined / null）原样返回 base；未知算子不放大（由 readOps 报错）。
 */
export function opsTriangleCount(base: number, ops: unknown, ctx?: OpTriangleContext): number {
  if (!isPlainRecord(ops)) return base;
  let tri = base;
  for (const contract of OPS_CONTRACTS) {
    const decl = ops[contract.id];
    if (decl === undefined || decl === null) continue;
    if (typeof contract.triangleRule !== "function" || !isPlainRecord(decl)) continue;
    tri = contract.triangleRule(tri, decl, ctx);
  }
  return tri;
}
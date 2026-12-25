/**
 * 空间排布协议层（Layout Protocol）· 零域词契约。
 *
 * 把"落在哪 / 密度多大 / 多大尺寸 / 选哪个候选"从产品侧的空间过程里收拢为中性协议：
 * 空间场（SpatialField）→ 语义聚拢点（AttractionSite）→ 分布（DistributionSpec）→
 * 采样内核（ScatterRequest/ScatterResult）→ 候选择优（ScoreTerm / pickBestOf）→ 落位记录（PlacementRecord）。
 *
 * 硬口径：
 * - 只认点 / 通道 / 强度 / 势 / 分布 / 分数，不认建筑、地块、树、围栏等域名词（域词经字符串通道注入）；
 * - 全部纯函数；随机只从显式传入的 `Rng` 进入；
 * - 采样与合法性分离：采样器只按 `lambda / accept` 抽点，硬核禁放（`hardCore`）在 `accept` 里裁决；
 * - 字段契约与 `decision/` 同款：fail-closed（非法声明编译期报错，不做静默兜底）。
 */

import type { Rng } from "../rng.js";

/** 二维平面点（世界米；轴名沿用本仓 x / z 约定）。 */
export interface Vec2 {
  readonly x: number;
  readonly z: number;
}

/** 命名字段通道（由声明侧注入，如 `slope` / `dRim` / `elev`）。 */
export type FieldChannel = string;

/** 一次场求值的全部通道值。 */
export type FieldValues = Readonly<Record<FieldChannel, number>>;

/** 统一空间场：命名通道的纯函数集合（同点同输入同输出）。 */
export interface SpatialField<Ctx = unknown> {
  readonly channels: readonly FieldChannel[];
  sample(p: Vec2, ctx: Ctx): FieldValues;
}

/** 场组合算子名。 */
export type FieldOpName = "mul" | "add" | "scale" | "clamp" | "ramp" | "product";

/**
 * 场组合算子：从若干输入通道派生一个具名新通道。
 * - `mul` / `add`：二元（`inputs[0]` 与 `inputs[1]`），缺 `inputs[1]` 时与常量 `w` 运算；
 * - `scale`：`input × w`；`clamp`：`clamp(input, a, b)`；`ramp`：`smoothstep(a, b, input)`；
 * - `product`：`Π inputs[i]`（负值按 0 处理）。
 */
export interface FieldOp {
  readonly name: FieldChannel;
  readonly op: FieldOpName;
  readonly input?: FieldChannel;
  readonly inputs?: readonly FieldChannel[];
  readonly w?: number;
  readonly a?: number;
  readonly b?: number;
}

/** 语义聚拢点类别：定点 / 轴段 / 面域中心 / 折线带。 */
export type AttractionKind = "anchor" | "axis" | "patch" | "trail";

/** 衰减核：高斯 / 反平方 / 线性（自变量为归一距离 d / radius）。 */
export type AttractionFalloff = "gauss" | "invSq" | "linear";

/** 聚拢点几何（缺省由声明侧编译而来；禁止求解器内凭空造坐标）。 */
export interface AttractionGeom {
  /** anchor / patch 的中心，或 axis 的起点。 */
  readonly at?: Vec2;
  /** axis 的端点。 */
  readonly a?: Vec2;
  readonly b?: Vec2;
  /** trail 的折线顶点。 */
  readonly poly?: readonly Vec2[];
  /** patch 半径（未给 `radius` 时作衰减尺度）。 */
  readonly radius?: number;
}

/** 语义聚拢点：声明锚点 + 权重 + 半径 + 衰减核 + 可选硬核（禁放半径）。 */
export interface AttractionSite {
  readonly id: string;
  readonly kind: AttractionKind;
  readonly weight: number;
  readonly radius: number;
  readonly falloff: AttractionFalloff;
  /** 距锚点（几何距离）小于该值的点视为禁放（硬核）。 */
  readonly hardCore?: number;
  readonly tags?: readonly string[];
  readonly geom: AttractionGeom;
}

/** 聚拢势求值结果：`soft` 为可加势，`hard` 表示落在任一硬核内。 */
export interface AttractionSample {
  readonly soft: number;
  readonly hard: boolean;
}

/** 采样域：轴对齐矩形 + 可选域过滤（域外按 `outside` 记账）。 */
export interface ScatterDomain {
  readonly min: Vec2;
  readonly max: Vec2;
  readonly accept?: (p: Vec2) => boolean;
}

/** 采样拒绝原因分桶（进账本 / ERA；禁止静默吞掉失败）。 */
export type RejectReason = "outside" | "tooClose" | "accept" | "cap" | "lowLambda";

export type RejectReasons = Readonly<Record<RejectReason, number>>;

/** 采样请求：非齐次强度 `lambda(p)` + 局部半径 `radius(p)` + 显式 rng。 */
export interface ScatterRequest<Ctx = unknown> {
  readonly domain: ScatterDomain;
  readonly lambda: (p: Vec2, ctx: Ctx) => number;
  readonly radius: (p: Vec2, ctx: Ctx) => number;
  readonly rng: Rng;
  /** 二阶守卫（硬核 / 坡度 / 占位）；返回 false 的点计入 `accept` 拒绝。 */
  readonly accept?: (p: Vec2, ctx: Ctx) => boolean;
  /** 采样点上限（缺省按域面积与最小半径估算，硬上限 200000）。 */
  readonly maxPoints?: number;
  /** 活跃点每轮环内候选数（缺省 24）。 */
  readonly k?: number;
  /** 首个种子的最大尝试次数（缺省 64）。 */
  readonly seedAttempts?: number;
  readonly ctx: Ctx;
}

/** 采样点：位置 + 朝向 + 局部强度（账本用）。 */
export interface ScatterPoint {
  readonly p: Vec2;
  readonly heading: number;
  readonly localLambda: number;
}

/** 采样结果：点集 + 分桶拒绝计数 + 总尝试数 + 估计的强度上界。 */
export interface ScatterResult {
  readonly points: readonly ScatterPoint[];
  readonly rejectReasons: RejectReasons;
  readonly attempts: number;
  readonly lambdaMax: number;
}

/** 连续量 / 离散量分布声明（有限支撑与截断，禁止无界幂律）。 */
export type DistributionSpec =
  | { readonly kind: "uniform"; readonly min: number; readonly max: number }
  | { readonly kind: "powerLaw"; readonly min: number; readonly max: number; readonly alpha: number }
  | { readonly kind: "lognormal"; readonly mu: number; readonly sigma: number; readonly min: number; readonly max: number }
  | { readonly kind: "mixture"; readonly parts: readonly { readonly weight: number; readonly spec: DistributionSpec }[] }
  | { readonly kind: "discrete"; readonly values: readonly { readonly value: string; readonly weight: number }[] };

/** 一次分布抽样：值 + 所用随机数（便于回放）。 */
export interface DistributionSample<T = number | string> {
  readonly value: T;
  readonly u: number;
}

/** 候选提案：任何可被评分的完整布局候选（宏观候选 / 槽位绑定方案 / 群落方案）。 */
export interface Proposal {
  readonly id: string;
  readonly payload?: unknown;
  readonly meta?: Readonly<Record<string, number>>;
}

/** 软目标代价项：`cost` 越小越好；`score = Σ weight × cost`。 */
export interface ScoreTerm<P extends Proposal = Proposal> {
  readonly id: string;
  readonly weight: number;
  cost(p: P): number;
  readonly tags?: readonly string[];
}

/** 候选级守卫（只拦 fail；unknown 保留并记账）。 */
export type ProposalGuard<P extends Proposal = Proposal> = (p: P) => "pass" | "fail" | "unknown";

/** 候选择优请求：K 候选（由传入 rng 生成）→ 打分 → 确定性取最小。 */
export interface PickRequest<P extends Proposal = Proposal> {
  readonly candidates: (rng: Rng, k: number) => P[];
  readonly terms: readonly ScoreTerm<P>[];
  readonly k: number;
  readonly guards?: readonly ProposalGuard<P>[];
  readonly rng: Rng;
}

export interface ScoredCandidate {
  readonly id: string;
  readonly score: number;
}

/** 择优结果：选中项 + 全部候选分数 + 最优与次优差（delta）+ 守卫拒绝计数。 */
export interface PickResult<P extends Proposal = Proposal> {
  readonly picked: P | null;
  readonly candidateScores: readonly ScoredCandidate[];
  readonly delta: number;
  readonly rejectedByGuard: number;
  readonly guardUnknowns: number;
}

/** 落位守卫三态裁决（与决策面 `ConstraintVerdict` 同口径）。 */
export interface PlacementGuardVerdict {
  readonly id: string;
  readonly verdict: "pass" | "fail" | "unknown";
}

/** 落位记录（`place.*` 站点）：与 `DecisionRecord` 同构进同一本 `DecisionLedger`。 */
export interface PlacementRecord {
  /** 站点名，约定 `place.<domain>.<object>`。 */
  readonly site: string;
  readonly seedKey: string;
  readonly pickedId: string;
  readonly position: readonly [number, number];
  readonly rotation: number;
  readonly scale: readonly [number, number, number];
  readonly fieldSamples?: FieldValues;
  readonly attraction?: AttractionSample;
  readonly candidateScores?: readonly ScoredCandidate[];
  readonly guardVerdicts?: readonly PlacementGuardVerdict[];
}

/** 语义产生式（N6）：声明式 `when → emit`，权重 / 优先级 / 守卫 / 因子全部挂声明。 */
export interface SemanticRuleWhen {
  readonly anyTags?: readonly string[];
  readonly allTags?: readonly string[];
  readonly band?: readonly string[];
  readonly field?: readonly { readonly channel: FieldChannel; readonly min?: number; readonly max?: number }[];
}

export interface SemanticRuleEmit {
  readonly type: string;
  readonly template?: Readonly<Record<string, unknown>>;
}

export interface SemanticRule {
  readonly id: string;
  readonly phase: string;
  readonly when: SemanticRuleWhen;
  readonly emit: SemanticRuleEmit;
  readonly count?: DistributionSpec | number;
  readonly weight: number;
  readonly priority?: number;
  readonly guards?: readonly string[];
  readonly factors?: readonly string[];
  readonly tags?: readonly string[];
}

/** 语义规则匹配上下文：标签 / 带型 / 场值。 */
export interface SemanticRuleContext {
  readonly tags?: readonly string[];
  readonly band?: string;
  readonly field?: FieldValues;
}

/** 最小费用指派结果：`assignment[row] = col`（无解或列不足时对应项为 null）。 */
export interface AssignmentResult {
  readonly assignment: readonly (number | null)[];
  readonly totalCost: number;
  readonly feasible: boolean;
}
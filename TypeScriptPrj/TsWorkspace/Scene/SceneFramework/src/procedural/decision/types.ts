/**
 * 声明式随机生成框架（DGF）· 核心契约（零域词）。
 *
 * 六个对象：`RuleEntry`（规则条目）/ `DecisionSite`（决策站点）/ `WeightFactor`（命名权重因子）
 * / `DrawPolicy`（抽取策略）/ `Constraint`（守卫，与审计门禁同一注册表）/ `DecisionRecord`（决策记录）。
 *
 * 硬口径：
 * - 引擎是纯函数：随机数由调用方以 `rollFor` 懒注入（有候选时才取），引擎不持有 RNG；
 * - 决策面只做"选择"：不碰坐标、不碰几何、不 import 任何域契约；
 * - 权重合成只走 `composeWeights`（具名因子连乘），禁止调用点手写匿名乘数；
 * - 守卫三态：`pass` 放行、`fail` 拦截（或降权）、`unknown` 不拦截但记账。
 */

/** 规则条目的可选决策提示（声明侧 `decision` 块派生）。 */
export interface RuleDecisionHints {
  /** 具名因子的逐条目覆盖乘数（缺省 1）。 */
  readonly factors?: Readonly<Record<string, number>>;
  /** 冷却键（缺省用条目 id）；`diversityCooling` 因子与 `DecisionLedger` 读数按它归并。 */
  readonly coolingKey?: string;
  /** `constrainedRetry` 的尝试上限（缺省取请求级配置）。 */
  readonly attemptLimit?: number;
  /** `withoutReplacement` 的代价（缺省 0）；用于"代价最小费用贪心"。 */
  readonly cost?: number;
}

/** 规则条目：任何可被抽到的声明（形制 / 变体 / 屋顶剖面 / 立面规则 / 房间程序 / 家具组 / 主题…）。 */
export interface RuleEntry {
  /** 条目 id（池内唯一；也是账本与记录里的命中键）。 */
  readonly id: string;
  /** 规则种类（与 `DecisionSite.kind` 对齐，如 `sitePattern` / `form` / `roofProfile`）。 */
  readonly kind: string;
  readonly tags?: Readonly<Record<string, string | number | boolean>>;
  /** 基准权重（声明值；引擎按 `positiveWeight` 口径合法化）。 */
  readonly baseWeight: number;
  /** 优先级；`priorityFirst` 策略先取最高档。 */
  readonly priority?: number;
  /** 必选保底：候选被守卫清空 / 权重全零时优先在保底集合内等概率。 */
  readonly guarantee?: boolean;
  readonly decision?: RuleDecisionHints;
}

/** 决策站点：一次选择发生的位置。`layer / purpose` 必须已在产品随机层级表登记。 */
export interface DecisionSite {
  /** 站点种类，如 `cluster.pattern` / `lot.variation`。 */
  readonly kind: string;
  readonly layer: string;
  readonly purpose: string;
  /** 站点实例键（cluster-0 / lot-3 / form-1 …），用于账本归并与摘要。 */
  readonly key: string;
  /** 随机 profile（如 `scene-v1` / `layered-v1`），仅作记录。 */
  readonly profile?: string;
}

/** 单个条目经单个因子得到的结果。 */
export interface FactorOutcome {
  readonly factor: number;
  readonly note?: string;
}

/** 命名权重因子：`weightFor(entry, ctx)` 返回非负有限乘数（或带备注的结果）。 */
export interface WeightFactor<Ctx = unknown> {
  readonly id: string;
  readonly defaultEnabled: boolean;
  readonly min?: number;
  weightFor(entry: RuleEntry, ctx: Ctx): number | FactorOutcome;
}

/** 守卫 / 约束三态结果。 */
export interface ConstraintVerdict {
  readonly status: 'pass' | 'fail' | 'unknown';
  readonly reason?: string;
}

export type ConstraintScope = 'decision' | 'audit' | 'both';
export type ConstraintSeverity = 'hard' | 'soft';
export type ConstraintMode = 'filter' | 'decay' | 'require';

/** 守卫 / 约束：决策时与审计时共用同一条定义。 */
export interface Constraint<Ctx = unknown> {
  /** 与审计门禁判据 id 同名（`gate:decision` / gate-ledger 用）。 */
  readonly id: string;
  readonly scope: ConstraintScope;
  readonly severity: ConstraintSeverity;
  /** 决策侧动作：`filter` 拦截、`decay` 降权（乘 `decay`）、`require` 拦截但记账（由调用方补强制件）。 */
  readonly mode: ConstraintMode;
  /** `mode === 'decay'` 时的乘数（缺省 0.25）。 */
  readonly decay?: number;
  test(ctx: Ctx, entry?: RuleEntry): ConstraintVerdict;
}

/** 权重分项（逐因子乘数，供解释与 `DecisionRecord`）。 */
export interface WeightBreakdown {
  readonly key: string;
  readonly base: number;
  readonly factors: Readonly<Record<string, number>>;
  readonly effective: number;
}

/** 抽取策略的候选条目。 */
export interface PolicyCandidate {
  readonly key: string;
  readonly weight: number;
  readonly priority?: number;
  readonly guarantee?: boolean;
  readonly cost?: number;
}

/** 抽取策略输入（`roll` 已由引擎懒取，空候选时不会调用）。 */
export interface PolicyInput {
  readonly candidates: readonly PolicyCandidate[];
  readonly roll: number;
}

/** 回退来源：`none` 正常命中；`guarantee` 保底集合；`pool-first` 退化取首项。 */
export type FallbackKind = 'none' | 'pool-first' | 'guarantee' | 'canonical';

export interface PolicyResult {
  readonly key: string | null;
  readonly fallback: FallbackKind;
}

/** 抽取策略。 */
export interface DrawPolicy {
  readonly id: string;
  /**
   * 是否不消耗随机数（确定性策略，如 `withoutReplacement`）：引擎据此跳过 `rollFor`（`roll` 记 `null`）。
   * 缺省 false。是否取流是策略自身契约，引擎不再按 id 名单猜（F-02 单一真源）。
   */
  readonly rollFree?: boolean;
  run(input: PolicyInput): PolicyResult;
}

/** 决策记录：一次 `decide` 的完整快照。 */
export interface DecisionRecord {
  readonly site: DecisionSite;
  readonly policy: string;
  /** 实际消耗的随机数；候选全被拦截 / 空池时为 `null`（未取流）。 */
  readonly roll: number | null;
  /** 0 起；`decideWithRetry` 递增。 */
  readonly attempt: number;
  readonly candidates: readonly {
    readonly id: string;
    readonly base: number;
    readonly factors: Readonly<Record<string, number>>;
    readonly effective: number;
    readonly guard?: { readonly ok: false; readonly id: string; readonly reason?: string };
  }[];
  /** `unknown` 守卫 id（不拦截，只记账）。 */
  readonly unknowns?: readonly string[];
  readonly picked: string | null;
  readonly fallback: FallbackKind;
  /** 记录短摘要（FNV-1a 十六进制），用于回放比对。 */
  readonly digest: string;
}

/** 决策请求：一次选择所需的全部声明侧输入。 */
export interface DecisionRequest {
  readonly site: DecisionSite;
  readonly entries: readonly RuleEntry[];
  /** 启用的因子 id，顺序即连乘顺序（须在注册表登记）。 */
  readonly factors?: readonly string[];
  /** 策略 id；缺省 `weighted`。 */
  readonly policy?: string;
  /** 参与的守卫 id（须在 `ConstraintBook` 登记；未知 id 启动期抛错）。 */
  readonly guards?: readonly string[];
}

/** 决策结果：命中条目 + 记录 + 命中的权重分项。 */
export interface DecisionResult {
  readonly picked: RuleEntry | null;
  readonly record: DecisionRecord;
  readonly breakdown?: WeightBreakdown;
}

/** `decideWithRetry` 的拒收判定。 */
export interface RetryVerdict {
  readonly ok: boolean;
  readonly reason?: string;
}

/** `decideWithRetry`：按 attempt 逐次 `decide` → 拒收则换 attempt 重抽 → 用尽回落。 */
export interface RetryOptions<Ctx = unknown> {
  /** 第 attempt 次尝试的随机流（通常来自 `variationScope(..., attempt)`）。 */
  readonly rollForAttempt: (attempt: number) => () => number;
  readonly accept?: (entry: RuleEntry, context: { readonly attempt: number; readonly roll: number | null }) => boolean | RetryVerdict;
  readonly attemptLimit?: number;
}

export interface RetryResult {
  readonly picked: RuleEntry | null;
  readonly accepted: boolean;
  readonly fallback: boolean;
  readonly attempts: readonly DecisionRecord[];
}
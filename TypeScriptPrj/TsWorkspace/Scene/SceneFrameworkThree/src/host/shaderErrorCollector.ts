/**
 * 着色器编译 / 链接失败采集器（纯状态机，不依赖 WebGL / DOM）。
 *
 * 背景：three 在着色器编译失败时默认只往控制台打一条 `THREE.WebGLProgram: Shader Error`，
 * 页面其余部分照常运行——模型面板曾出现「场景、线框、天空都在，唯独建筑不出画」且界面无任何提示。
 * 这里把失败事实收成可查询、可订阅的诊断快照，供宿主 HUD / 控制台桥透出，不再静默。
 */

/** 失败阶段：顶点 / 片元 / 程序链接（无法细分时归 `unknown`）。 */
export type ShaderErrorStage = 'vertex' | 'fragment' | 'program' | 'unknown';

/** 一条去重后的着色器失败记录。 */
export interface ShaderIssue {
  readonly stage: ShaderErrorStage;
  /** 可选来源名（如材质名）；未知为空串。 */
  readonly name: string;
  /** 编译 / 链接日志（截断到 `logCharLimit`）。 */
  readonly log: string;
  /** 同一失败累计出现次数（去重键：stage + name + log）。 */
  readonly count: number;
  readonly firstAt: number;
  readonly lastAt: number;
}

/** 采集快照（不可变，可安全跨线程 / 跨模块传递）。 */
export interface ShaderDiagnosticsSnapshot {
  /** 累计失败次数（含被截断 / 丢弃后的计数）。 */
  readonly total: number;
  /** 去重后的条目数。 */
  readonly distinct: number;
  /** 去重条目（按首次出现顺序，最多 `maxIssues` 条）。 */
  readonly issues: readonly ShaderIssue[];
  /** 是否因超过 `maxIssues` 丢弃过新条目。 */
  readonly truncated: boolean;
}

/** 采集输入。 */
export interface ShaderErrorInput {
  readonly stage?: string;
  readonly name?: string;
  readonly log: string;
}

export interface ShaderErrorCollectorOptions {
  /** 去重条目上限；缺省 16。 */
  readonly maxIssues?: number;
  /** 单条日志保留字符上限；缺省 2000。 */
  readonly logCharLimit?: number;
  /** 时钟（测试注入）；缺省 `Date.now`。 */
  readonly now?: () => number;
}

function normalizeStage(stage: string | undefined): ShaderErrorStage {
  if (stage === 'vertex' || stage === 'fragment' || stage === 'program') return stage;
  return 'unknown';
}

const EMPTY_SNAPSHOT: ShaderDiagnosticsSnapshot = Object.freeze({
  total: 0,
  distinct: 0,
  issues: Object.freeze([]),
  truncated: false,
});

export class ShaderErrorCollector {
  private readonly maxIssues: number;
  private readonly logCharLimit: number;
  private readonly clock: () => number;
  private readonly byKey = new Map<string, ShaderIssue>();
  private total = 0;
  private dropped = 0;

  constructor(options: ShaderErrorCollectorOptions = {}) {
    this.maxIssues = Math.max(1, Math.floor(options.maxIssues ?? 16));
    this.logCharLimit = Math.max(64, Math.floor(options.logCharLimit ?? 2000));
    this.clock = options.now ?? Date.now;
  }

  /**
   * 记录一次失败。空日志视为「编译通过 / 无错误」，不入账并返回 null。
   * 同一失败再次出现只累加 count，不新增条目（同屏多材质共享一个坏 chunk 时不会刷屏）。
   */
  record(input: ShaderErrorInput): ShaderIssue | null {
    const raw = typeof input.log === 'string' ? input.log.trim() : '';
    if (!raw) return null;
    const log = raw.length > this.logCharLimit ? `${raw.slice(0, this.logCharLimit)}…` : raw;
    const stage = normalizeStage(input.stage);
    const name = typeof input.name === 'string' ? input.name : '';
    const key = `${stage}|${name}|${log}`;
    const at = this.clock();
    this.total += 1;

    const existing = this.byKey.get(key);
    if (existing) {
      const next: ShaderIssue = Object.freeze({ ...existing, count: existing.count + 1, lastAt: at });
      this.byKey.set(key, next);
      return next;
    }
    if (this.byKey.size >= this.maxIssues) {
      this.dropped += 1;
      return null;
    }
    const issue: ShaderIssue = Object.freeze({
      stage,
      name,
      log,
      count: 1,
      firstAt: at,
      lastAt: at,
    });
    this.byKey.set(key, issue);
    return issue;
  }

  /** 当前诊断快照；无失败时返回冻结的空快照。 */
  snapshot(): ShaderDiagnosticsSnapshot {
    if (this.byKey.size === 0 && this.total === 0 && this.dropped === 0) return EMPTY_SNAPSHOT;
    const issues = Object.freeze([...this.byKey.values()]);
    return Object.freeze({
      total: this.total,
      distinct: issues.length,
      issues,
      truncated: this.dropped > 0,
    });
  }

  /** 是否已有失败记录（HUD / 门禁快速判据）。 */
  get hasErrors(): boolean {
    return this.total > 0;
  }

  /** 清空记录（重建宿主时复位）。 */
  clear(): void {
    this.byKey.clear();
    this.total = 0;
    this.dropped = 0;
  }
}
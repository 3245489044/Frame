/**
 * 分段计划管线契约（通用）：阶段 Runner 注册表 + 顺序执行 + partial 诊断。
 *
 * 纪律：
 * - 阶段之间只交接纯数据 Plan，不互调私有函数；
 * - 阶段未注册不抛异常、不凭空造数据：记一条 `pipeline/partial` 诊断并返回 partial 结果，
 *   由调用方决定回退旧路径；
 * - 落件副作用不进入本模块，由独立 emit 壳承接（见 assemble/emit.ts）。
 */

import type { Diagnostic, DiagnosticSeverity } from '../diagnostics.js';

/** 阶段共享上下文最小契约：至少要带诊断账本。 */
export interface PipelineContext {
  readonly diagnostics: Diagnostic[];
}

/** 阶段 Runner：读上游输入 / Plan，产出本阶段 Plan；缺失时返回降级结果并记账。 */
export interface StageRunner<In, Out, TCtx extends PipelineContext = PipelineContext> {
  readonly stage: string;
  run(input: In, ctx: TCtx): Out;
}

/** 记一条阶段诊断（默认 warning）。 */
export function recordStageDiagnostic<TCtx extends PipelineContext>(
  ctx: TCtx,
  stage: string,
  code: string,
  message: string,
  severity: DiagnosticSeverity = 'warning',
): void {
  ctx.diagnostics.push({ severity, code, message, stage });
}

/** 阶段 Runner 注册表：按阶段名登记与取用。 */
export class StageRegistry<TCtx extends PipelineContext = PipelineContext> {
  private readonly runners = new Map<string, StageRunner<unknown, unknown, TCtx>>();

  register<In, Out>(runner: StageRunner<In, Out, TCtx>): this {
    this.runners.set(runner.stage, runner as unknown as StageRunner<unknown, unknown, TCtx>);
    return this;
  }

  has(stage: string): boolean {
    return this.runners.has(stage);
  }

  get<In, Out>(stage: string): StageRunner<In, Out, TCtx> | undefined {
    return this.runners.get(stage) as StageRunner<In, Out, TCtx> | undefined;
  }
}

/** 顺序执行结果：完整跑完时 partial=false；任一阶段缺失即停并返回 partial。 */
export interface PipelineRunResult<TOut> {
  readonly output: TOut | undefined;
  readonly partial: boolean;
  readonly missing: readonly string[];
}

/**
 * 按阶段名顺序串联执行：每个阶段承接上一阶段输出；遇到未注册阶段即记诊断并返回 partial。
 * 不吞阶段内部异常（由 Runner 自身把缺数据翻译成降级 Out 并记录）。
 */
export function runStageChain<TOut, TCtx extends PipelineContext>(
  stages: readonly string[],
  registry: StageRegistry<TCtx>,
  initial: TOut,
  ctx: TCtx,
): PipelineRunResult<TOut> {
  let current = initial;
  for (const name of stages) {
    const runner = registry.get<TOut, TOut>(name);
    if (!runner) {
      recordStageDiagnostic(ctx, name, 'pipeline/partial', `阶段 ${name} 未注册，返回 partial`);
      return { output: undefined, partial: true, missing: [name] };
    }
    current = runner.run(current, ctx);
  }
  return { output: current, partial: false, missing: [] };
}
/**
 * 分帧构建调度器：把构建 stage 按 after 拓扑排序后，按每帧毫秒预算切片执行。
 *
 * - 同层 stage 按输入顺序稳定输出；
 * - requires 不满足能力位的 stage 直接跳过；
 * - 单帧累计耗时达到预算就让出一帧；
 * - msPerFrame <= 0 表示不分帧，一次性跑完。
 *
 * 上下文 C 由调用方给出，只要求它带 `capabilities` 与 `stage` 两个字段；
 * 执行前会给 stage 一份 `stage` 已改为自身 id 的浅拷贝，原 ctx 不被污染。
 */

/** 调度器需要的最小上下文形状；其余字段（根节点、物理、资源…）由 C 带入。 */
export interface BuildContextLike {
  /** 本次构建具备的能力位。 */
  readonly capabilities: ReadonlySet<string>;
  /** 当前正在执行的 stage id（由调度器写入）。 */
  readonly stage: string;
}

export interface SchedulableStage<C> {
  readonly id: string;
  /** 能力位要求；空表示所有地图都跑。 */
  readonly requires?: readonly string[];
  /** 依赖的其它 stage，调度器按拓扑序执行。 */
  readonly after?: readonly string[];
  /** 估算成本（毫秒），供分帧预算切分。 */
  readonly costMs?: number;
  build(ctx: C): void | Promise<void>;
}

export interface BuildBudget {
  /** 每帧构建预算（毫秒）；0 表示不分帧。 */
  readonly msPerFrame: number;
  /** 让出主线程一次，供渲染与输入；缺省时回退到调度器注入的实现。 */
  readonly yieldToFrame?: () => Promise<void>;
}

export interface BuildSchedulerOptions {
  /** 单调时钟，默认 performance.now（Node 下回退 Date.now）。 */
  readonly now?: () => number;
  /** 让出主线程一次；未注入时回退到 build 预算里的 yieldToFrame。 */
  readonly yieldToFrame?: () => Promise<void>;
}

function defaultNow(): number {
  const perf = (globalThis as { performance?: { now?: () => number } }).performance;
  return typeof perf?.now === "function" ? perf.now() : Date.now();
}

function defaultYield(): Promise<void> {
  const schedule = (globalThis as { setTimeout?: (fn: () => void, ms?: number) => unknown }).setTimeout;
  return new Promise<void>((resolve) => {
    if (schedule) schedule(resolve, 0);
    else resolve();
  });
}

export class BuildScheduler<C extends BuildContextLike = BuildContextLike> {
  private readonly nowFn: () => number;
  private readonly injectedYield: (() => Promise<void>) | null;

  constructor(options: BuildSchedulerOptions = {}) {
    this.nowFn = options.now ?? defaultNow;
    this.injectedYield = options.yieldToFrame ?? null;
  }

  async run(stages: readonly SchedulableStage<C>[], ctx: C, budget: BuildBudget): Promise<void> {
    const ordered = orderStages(stages);
    const framed = budget.msPerFrame > 0;
    const yieldToFrame = this.injectedYield ?? budget.yieldToFrame ?? defaultYield;
    let frameStart = framed ? this.nowFn() : 0;

    for (const stage of ordered) {
      if (!satisfies(stage, ctx)) continue;

      // C 是只读上下文；给 stage 传一份可变副本，只改 stage 字段。
      const stageCtx = { ...ctx, stage: stage.id } as C;
      await stage.build(stageCtx);

      if (framed && this.nowFn() - frameStart >= budget.msPerFrame) {
        await yieldToFrame();
        frameStart = this.nowFn();
      }
    }
  }
}

function satisfies<C extends BuildContextLike>(stage: SchedulableStage<C>, ctx: C): boolean {
  const requires = stage.requires;
  if (!requires || requires.length === 0) return true;
  for (const capability of requires) {
    if (!ctx.capabilities.has(capability)) return false;
  }
  return true;
}

/** 分层拓扑排序：每轮取所有入度为 0 的节点，层内保持输入顺序。 */
function orderStages<C>(stages: readonly SchedulableStage<C>[]): readonly SchedulableStage<C>[] {
  const count = stages.length;
  const indexById = new Map<string, number>();
  for (let i = 0; i < count; i++) {
    const id = stages[i].id;
    if (indexById.has(id)) throw new Error(`BuildScheduler: stage id 重复: ${id}`);
    indexById.set(id, i);
  }

  const indegree = new Array<number>(count).fill(0);
  const dependents: number[][] = Array.from({ length: count }, () => []);

  for (let i = 0; i < count; i++) {
    const stage = stages[i];
    for (const dependency of stage.after ?? []) {
      const dependencyIndex = indexById.get(dependency);
      if (dependencyIndex === undefined) {
        throw new Error(`BuildScheduler: stage "${stage.id}" 依赖不存在的 stage "${dependency}"`);
      }
      indegree[i]++;
      dependents[dependencyIndex].push(i);
    }
  }

  const emitted = new Array<boolean>(count).fill(false);
  const ordered: SchedulableStage<C>[] = [];
  let emittedCount = 0;

  while (emittedCount < count) {
    const layer: number[] = [];
    for (let i = 0; i < count; i++) {
      if (!emitted[i] && indegree[i] === 0) layer.push(i);
    }

    if (layer.length === 0) {
      const stuck: string[] = [];
      for (let i = 0; i < count; i++) {
        if (!emitted[i]) stuck.push(stages[i].id);
      }
      throw new Error(`BuildScheduler: stage 依赖存在环: ${stuck.join(", ")}`);
    }

    for (const index of layer) {
      emitted[index] = true;
      ordered.push(stages[index]);
      emittedCount++;
    }
    for (const index of layer) {
      for (const dependent of dependents[index]) indegree[dependent]--;
    }
  }

  return ordered;
}
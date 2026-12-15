/**
 * 构建 stage 计划：能力位筛选 + 稳定拓扑排序，是"一套 stage 引擎"的唯一实现。
 *
 * 这个模块只做三件事：判定某个 stage 在本次构建里跑不跑、把声明顺序理成执行顺序、
 * 把选中的 stage 依次交给调用方执行。它不认识 THREE、不认识具体地图，也不管执行是
 * 同步跑完还是分帧切片——那是两个 driver 的事：
 *
 * - `BuildScheduler`（`buildScheduler.ts`）：异步、按毫秒预算让出主线程；
 * - `runStagesNow`（本文件末尾）：同步、一次跑完，给"构建期不能 await"的调用方用。
 *
 * 两者共用本文件的 `planStages`，所以能力位语义与顺序永远只有一处定义。
 */

/** stage 声明里与"跑不跑、什么时候跑"有关的部分；执行体由调用方自带。 */
export interface StagePlanEntry {
  readonly id: string;
  /** 必须具备的能力位；空表示所有地图都跑。 */
  readonly requires?: readonly string[];
  /** 一票否决的能力位：任一存在则跳过（用于"非此即彼"的布局分支）。 */
  readonly excludes?: readonly string[];
  /** 依赖的其它 stage，按拓扑序执行。 */
  readonly after?: readonly string[];
  /**
   * 估算成本（毫秒），供计划期分帧预算预分组参考。
   * 当前 BuildScheduler 的让出决策只看真实累计墙钟，此字段暂不参与调度；
   * 仅作声明式元数据保留，后续预算切片迭代再消费（见 O-01）。
   */
  readonly costMs?: number;
}

/** 能力位判定：`requires` 全中且 `excludes` 全不中才跑。 */
export function satisfiesStage(
  stage: StagePlanEntry,
  capabilities: ReadonlySet<string>,
): boolean {
  const requires = stage.requires;
  if (requires) {
    for (const capability of requires) {
      if (!capabilities.has(capability)) return false;
    }
  }
  const excludes = stage.excludes;
  if (excludes) {
    for (const capability of excludes) {
      if (capabilities.has(capability)) return false;
    }
  }
  return true;
}

/** 分层拓扑排序：每轮取所有入度为 0 的节点，层内保持输入顺序。 */
export function orderStages<T extends StagePlanEntry>(stages: readonly T[]): readonly T[] {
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
  const ordered: T[] = [];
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

/** 本次构建实际要跑的 stage：先排序再按能力位筛选，顺序即执行顺序。 */
export function planStages<T extends StagePlanEntry>(
  stages: readonly T[],
  capabilities: ReadonlySet<string>,
): readonly T[] {
  const ordered = orderStages(stages);
  const planned: T[] = [];
  for (const stage of ordered) {
    if (satisfiesStage(stage, capabilities)) planned.push(stage);
  }
  return planned;
}

/**
 * 同步 driver：按 `planStages` 给出的顺序把 stage 逐个交给 `run`，一次跑完。
 *
 * 给"构建期不能 await"的调用方用（比如在同步建图流程里）。它不接管执行体，
 * 因此调用方的 stage 自带计时、错误处理与上下文，行为与手写循环逐行等价。
 */
export function runStagesNow<T extends StagePlanEntry>(
  stages: readonly T[],
  capabilities: ReadonlySet<string>,
  run: (stage: T) => void,
): void {
  for (const stage of planStages(stages, capabilities)) run(stage);
}
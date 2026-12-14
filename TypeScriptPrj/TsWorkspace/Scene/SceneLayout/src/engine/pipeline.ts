/**
 * 阶段管线：阶段注册表 + 拓扑调度。
 *
 * 拓扑排序与能力位筛选复用 scene-framework 的 `planStages`（稳定分层拓扑序、
 * requires/excludes 筛选）；本层只补充上下文绑定与执行入口。内核不决定阶段语义，
 * 阶段读哪些 key、写哪些 key 由接入域在阶段实现内声明。
 */

import { planStages, type StagePlanEntry } from "scene-framework";

import type { ContextMap, GenerationContext } from "./context.js";

/** 一个可被管线调度的编排阶段。 */
export interface EngineStage<K extends ContextMap = ContextMap> extends StagePlanEntry {
  /** 阶段体：经上下文读写产物，经句柄取诊断/随机；不直接互引其它阶段。 */
  run(ctx: GenerationContext<K>): void;
}

export class Pipeline<K extends ContextMap = ContextMap> {
  private readonly stages: EngineStage<K>[] = [];

  /** 注册阶段；后注册的同层阶段保持输入顺序。 */
  register(stage: EngineStage<K>): this {
    this.stages.push(stage);
    return this;
  }

  /** 按依赖拓扑 + 能力位筛选后的顺序依次执行。 */
  run(ctx: GenerationContext<K>, capabilities: ReadonlySet<string> = new Set()): void {
    for (const stage of planStages(this.stages, capabilities)) {
      stage.run(ctx);
    }
  }

  /** 已注册阶段数（供装配层核对）。 */
  get size(): number {
    return this.stages.length;
  }
}

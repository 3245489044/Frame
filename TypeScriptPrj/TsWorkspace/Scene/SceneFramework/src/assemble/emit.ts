/**
 * 唯一落件器通用壳（通用）：把纯 Plan 节点逐条交给落件回调，把闭合问题交给闭合回调。
 *
 * Plan 保持纯数据；副作用只通过 hooks 注入，装配内核调用方负责决定怎么落。
 */

/** 最小 Plan 形状：节点列表 + 闭合问题列表。 */
export interface EmitPlanShape<TNode, TClosure> {
  readonly nodes: readonly TNode[];
  readonly closure: readonly TClosure[];
}

/** 落件回调集合。 */
export interface EmitHooks<TNode, TClosure> {
  place(node: TNode): void;
  closure(issue: TClosure): void;
}

/** 按顺序落节点与闭合问题，返回落件数（诊断用）。 */
export function emitPlan<TNode, TClosure>(
  plan: EmitPlanShape<TNode, TClosure>,
  hooks: EmitHooks<TNode, TClosure>,
): number {
  for (const node of plan.nodes) hooks.place(node);
  for (const issue of plan.closure) hooks.closure(issue);
  return plan.nodes.length;
}
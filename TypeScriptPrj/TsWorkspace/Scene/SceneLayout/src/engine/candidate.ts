/**
 * 候选编排四步骨架：生成 → 约束过滤 → 打分排序 → 落位。
 *
 * 主干固定，四步策略全部由接入域实现；候选类型、落位类型、上下文类型均为泛型。
 * 评分 `-Infinity` 表示否决（由打分策略约定）；主干按分值降序排列后交落位步。
 *
 * 注意：现有三条落位链（模板 / 散点 / 自动排布）的过滤与打分口径尚未对齐，
 * 本骨架先定型；接入时逐条等价迁移，随机消耗顺序与排序口径以回归守底。
 */

export interface Scored<Candidate> {
  readonly candidate: Candidate;
  readonly score: number;
}

export interface CandidatePipeline<Candidate, Placement, Ctx> {
  /** 1 生成候选：只抽样，不做互斥与排序。 */
  generate(ctx: Ctx): readonly Candidate[];
  /** 2 约束过滤：返回保留的候选；否决理由由策略侧记入诊断。 */
  filter(candidates: readonly Candidate[], ctx: Ctx): readonly Candidate[];
  /** 3 打分：返回带分值候选；`-Infinity` 否决。 */
  score(candidates: readonly Candidate[], ctx: Ctx): readonly Scored<Candidate>[];
  /** 4 落位：按降序提交，回填占用/组状态。 */
  place(scored: readonly Scored<Candidate>[], ctx: Ctx): readonly Placement[];
}

/** 按四步骨架跑一遍；排序为降序，落位步拿到有序候选。 */
export function runCandidatePipeline<Candidate, Placement, Ctx>(
  pipeline: CandidatePipeline<Candidate, Placement, Ctx>,
  ctx: Ctx,
): readonly Placement[] {
  const generated = pipeline.generate(ctx);
  const filtered = pipeline.filter(generated, ctx);
  const scored = pipeline.score(filtered, ctx);
  const ordered = [...scored].sort((a, b) => b.score - a.score);
  return pipeline.place(ordered, ctx);
}

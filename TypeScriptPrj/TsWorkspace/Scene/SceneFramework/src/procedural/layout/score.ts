/**
 * 候选择优（N4）与最小费用指派（Hungarian）· 纯函数。
 *
 * - `scoreProposal(proposal, terms) = Σ weight_i · cost_i(proposal)`（越小越好）；
 * - `pickBestOf`：由传入 `rng` 生成 K 个候选 → 候选级三态守卫（只拦 fail）→ 打分 → 确定性取最小
 *   （同分取先出现者）→ 记录全部候选分数与 `delta = 次优 − 最优`（不足两个有效候选记 0）；
 * - `solveMinCostAssignment`：矩形代价矩阵（行 = 待分配项，列 = 槽位）最小费用指派；
 *   `Infinity` 视为禁配边；行数 > 列数或无可行完全匹配时 `feasible = false`。
 */

import type { Rng } from "../rng.js";
import type {
  AssignmentResult,
  PickRequest,
  PickResult,
  Proposal,
  ScoredCandidate,
  ScoreTerm,
} from "./types.js";

/** 单个候选的总代价（非有限项按 0 忽略并计入，防止 NaN 污染比较）。 */
export function scoreProposal<P extends Proposal>(proposal: P, terms: readonly ScoreTerm<P>[]): number {
  let total = 0;
  for (const term of terms) {
    const weight = Number.isFinite(term.weight) ? term.weight : 0;
    const cost = term.cost(proposal);
    if (Number.isFinite(cost)) total += weight * cost;
  }
  return total;
}

/**
 * K 候选择优。`picked === null` 表示全部候选被守卫拒绝或候选为空（不回退到未评分项）。
 */
export function pickBestOf<P extends Proposal>(req: PickRequest<P>): PickResult<P> {
  const { rng, k, terms, guards } = req;
  const raw = req.candidates(rng, Math.max(1, Math.floor(k)));
  const scored: { proposal: P; score: number; order: number }[] = [];
  let rejectedByGuard = 0;
  let guardUnknowns = 0;
  for (let order = 0; order < raw.length; order += 1) {
    const proposal = raw[order]!;
    let rejected = false;
    if (guards) {
      for (const guard of guards) {
        const verdict = guard(proposal);
        if (verdict === "fail") {
          rejectedByGuard += 1;
          rejected = true;
          break;
        }
        if (verdict === "unknown") guardUnknowns += 1;
      }
    }
    if (rejected) continue;
    scored.push({ proposal, score: scoreProposal(proposal, terms), order });
  }
  const candidateScores: ScoredCandidate[] = scored.map((item) => ({ id: item.proposal.id, score: item.score }));
  if (scored.length === 0) {
    return { picked: null, candidateScores, delta: 0, rejectedByGuard, guardUnknowns };
  }
  const sorted = scored.slice().sort((a, b) => (a.score < b.score ? -1 : a.score > b.score ? 1 : a.order - b.order));
  const best = sorted[0]!;
  const delta = sorted.length >= 2 ? sorted[1]!.score - best.score : 0;
  return { picked: best.proposal, candidateScores, delta, rejectedByGuard, guardUnknowns };
}

/**
 * 最小费用指派（Hungarian / e-maxx 势能版，O(n²m)）。
 *
 * @param cost 行优先代价矩阵；非有限值表示禁配边。`rows <= cols` 时直接解；`rows > cols` 时转置求解再把结果映射回行。
 */
export function solveMinCostAssignment(cost: readonly (readonly number[])[]): AssignmentResult {
  const rows = cost.length;
  const cols = rows > 0 ? cost[0]!.length : 0;
  if (rows === 0 || cols === 0) return { assignment: new Array(rows).fill(null), totalCost: 0, feasible: rows === 0 };
  const transposed = rows > cols;
  const n = transposed ? cols : rows;
  const m = transposed ? rows : cols;
  const at = (i: number, j: number): number => {
    const v = transposed ? cost[j]![i]! : cost[i]![j]!;
    return Number.isFinite(v) ? v : BIG;
  };
  const BIG = 1e12;
  const INF = 1e30;
  const u = new Array<number>(n + 1).fill(0);
  const v = new Array<number>(m + 1).fill(0);
  const p = new Array<number>(m + 1).fill(0);
  const way = new Array<number>(m + 1).fill(0);

  for (let i = 1; i <= n; i += 1) {
    p[0] = i;
    let j0 = 0;
    const minv = new Array<number>(m + 1).fill(INF);
    const used = new Array<boolean>(m + 1).fill(false);
    do {
      used[j0] = true;
      const i0 = p[j0]!;
      let delta = INF;
      let j1 = 0;
      for (let j = 1; j <= m; j += 1) {
        if (used[j]) continue;
        const cur = at(i0 - 1, j - 1) - u[i0]! - v[j]!;
        if (cur < minv[j]!) {
          minv[j] = cur;
          way[j] = j0;
        }
        if (minv[j]! < delta) {
          delta = minv[j]!;
          j1 = j;
        }
      }
      for (let j = 0; j <= m; j += 1) {
        if (used[j]) {
          u[p[j]!] = (u[p[j]!] ?? 0) + delta;
          v[j] = (v[j] ?? 0) - delta;
        } else {
          minv[j] = (minv[j] ?? INF) - delta;
        }
      }
      j0 = j1;
    } while (p[j0] !== 0);
    do {
      const j1 = way[j0]!;
      p[j0] = p[j1]!;
      j0 = j1;
    } while (j0 !== 0);
  }

  const assignment = new Array<number | null>(rows).fill(null);
  let totalCost = 0;
  let feasible = true;
  for (let j = 1; j <= m; j += 1) {
    const row = p[j]!;
    if (row === 0) continue;
    const raw = transposed ? cost[j - 1]![row - 1]! : cost[row - 1]![j - 1]!;
    if (!Number.isFinite(raw)) {
      feasible = false;
      continue;
    }
    assignment[row - 1] = j - 1;
    totalCost += raw;
  }
  for (const item of assignment) if (item === null) feasible = false;
  return { assignment, totalCost: feasible ? totalCost : Number.POSITIVE_INFINITY, feasible };
}

/** 便于测试 / 调用方的别名（与文档命名一致）。 */
export const minCostAssignment = solveMinCostAssignment;

export type { Rng };
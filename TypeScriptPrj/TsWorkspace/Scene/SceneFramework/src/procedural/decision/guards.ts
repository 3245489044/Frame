/**
 * 守卫 / 约束注册表（`ConstraintBook`）：决策面与审计面共用同一批定义。
 *
 * 三态口径：`pass` 放行；`fail` 由 `mode` 决定拦截（`filter` / `require`）或降权（`decay`）；
 * `unknown` 读数缺失，不拦截、不降权，只把 id 记入 `unknowns`（避免度量未补齐时误杀）。
 */

import type { Constraint, ConstraintVerdict, RuleEntry } from "./types.js";

/** 约束簿：按 id 注册；重复登记或未知 id 直接抛错。 */
export class ConstraintBook<Ctx = unknown> {
  private readonly constraints = new Map<string, Constraint<Ctx>>();
  /** 登记即记名：id 账本独立于 Map，`ids()` 不依赖迭代器展开。 */
  private readonly order: string[] = [];

  register(...constraints: readonly Constraint<Ctx>[]): this {
    for (const constraint of constraints) {
      if (this.constraints.has(constraint.id)) throw new Error(`Constraint 重复登记：${constraint.id}`);
      this.constraints.set(constraint.id, constraint);
      this.order.push(constraint.id);
    }
    return this;
  }

  has(id: string): boolean {
    return this.constraints.has(id);
  }

  get(id: string): Constraint<Ctx> | undefined {
    return this.constraints.get(id);
  }

  ids(): string[] {
    return this.order.slice();
  }

  /** 按 id 顺序解析；未登记的 id 直接抛错。 */
  resolve(ids: readonly string[]): readonly Constraint<Ctx>[] {
    return ids.map((id) => {
      const constraint = this.constraints.get(id);
      if (!constraint) throw new Error(`Constraint 未登记：${id}`);
      return constraint;
    });
  }
}

/** 单条目守卫结论：是否被拦截（首个拦截原因）、降权乘数、未知项。 */
export interface GuardOutcome {
  readonly blocked?: { readonly id: string; readonly reason?: string };
  readonly decay: number;
  readonly unknowns: readonly string[];
}

/** 逐条目求值一组约束；`filter` / `require` 拦截，`decay` 乘性降权，`pass` / `unknown` 放行。 */
export function evaluateGuards<Ctx>(
  constraints: readonly Constraint<Ctx>[],
  ctx: Ctx,
  entry: RuleEntry,
): GuardOutcome {
  let decay = 1;
  const unknowns: string[] = [];
  for (const constraint of constraints) {
    const verdict: ConstraintVerdict = constraint.test(ctx, entry);
    if (verdict.status === 'unknown') {
      unknowns.push(constraint.id);
      continue;
    }
    if (verdict.status === 'pass') continue;
    // fail：按 mode 处理
    if (constraint.mode === 'decay') {
      const factor = constraint.decay ?? 0.25;
      decay *= Number.isFinite(factor) && factor > 0 ? factor : 0;
      continue;
    }
    return {
      blocked: { id: constraint.id, ...(verdict.reason ? { reason: verdict.reason } : {}) },
      decay: 0,
      unknowns,
    };
  }
  return { decay, unknowns };
}
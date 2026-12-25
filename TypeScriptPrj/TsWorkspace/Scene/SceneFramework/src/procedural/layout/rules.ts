/**
 * 语义产生式（N6）：声明式 `when → emit` 规则匹配与加权选择。
 *
 * - `when` 只引用已声明标签 / 带型 / 场通道断言（未知名由声明期校验拦截）；
 * - 匹配 = `anyTags`（命中其一）+ `allTags`（全部命中）+ `band`（命中其一）+ `field`（区间断言）；
 * - 选择：先取最高 `priority` 档，再按 `weight` 轮盘（`roll ∈ [0,1)`，纯函数）。
 */

import type { Rng } from "../rng.js";
import type { SemanticRule, SemanticRuleContext, SemanticRuleWhen } from "./types.js";

function whenMatches(when: SemanticRuleWhen, ctx: SemanticRuleContext): boolean {
  const tags = ctx.tags ?? [];
  if (when.anyTags && when.anyTags.length > 0 && !when.anyTags.some((tag) => tags.includes(tag))) return false;
  if (when.allTags && when.allTags.length > 0) {
    for (const tag of when.allTags) if (!tags.includes(tag)) return false;
  }
  if (when.band && when.band.length > 0) {
    if (ctx.band === undefined || !when.band.includes(ctx.band)) return false;
  }
  if (when.field && when.field.length > 0) {
    const values = ctx.field ?? {};
    for (const assertion of when.field) {
      const value = values[assertion.channel];
      if (typeof value !== "number" || !Number.isFinite(value)) return false;
      if (assertion.min !== undefined && value < assertion.min) return false;
      if (assertion.max !== undefined && value > assertion.max) return false;
    }
  }
  return true;
}

/** 规则是否匹配上下文。 */
export function semanticRuleMatches(rule: SemanticRule, ctx: SemanticRuleContext): boolean {
  return whenMatches(rule.when, ctx);
}

/** 选出匹配规则的权重候选（保持声明顺序；权重非正 / 非有限按 0，不参与抽取）。 */
export function selectSemanticRules(rules: readonly SemanticRule[], ctx: SemanticRuleContext): readonly { readonly rule: SemanticRule; readonly weight: number }[] {
  const out: { readonly rule: SemanticRule; readonly weight: number }[] = [];
  for (const rule of rules) {
    if (!whenMatches(rule.when, ctx)) continue;
    const weight = Number.isFinite(rule.weight) && rule.weight > 0 ? rule.weight : 0;
    out.push({ rule, weight });
  }
  return out;
}

/** 按 `priority` 档 + 权重轮盘选一条规则；无匹配返回 null（必须由调用方记 `fallback`）。 */
export function pickSemanticRule(
  rules: readonly SemanticRule[],
  ctx: SemanticRuleContext,
  roll: number,
): SemanticRule | null {
  const matched = selectSemanticRules(rules, ctx);
  if (matched.length === 0) return null;
  let top = Number.NEGATIVE_INFINITY;
  for (const item of matched) {
    const priority = Number.isFinite(item.rule.priority) ? item.rule.priority! : 0;
    if (priority > top) top = priority;
  }
  const tier = matched.filter((item) => (Number.isFinite(item.rule.priority) ? item.rule.priority! : 0) === top);
  let total = 0;
  for (const item of tier) total += item.weight;
  const positive = tier.filter((item) => item.weight > 0);
  if (positive.length === 0) {
    // 权重全零：档内首条（确定性），由 ledger 记 fallback。
    return tier[0]!.rule;
  }
  const u = Math.min(1 - 1e-12, Math.max(0, roll));
  let acc = 0;
  for (const item of positive) {
    acc += item.weight;
    if (u * total < acc) return item.rule;
  }
  return positive[positive.length - 1]!.rule;
}

/** 带 Rng 的便捷入口（内部只调用一次 `rng.next()`；无匹配时不消耗随机数）。 */
export function drawSemanticRule(rules: readonly SemanticRule[], ctx: SemanticRuleContext, rng: Rng): SemanticRule | null {
  const matched = selectSemanticRules(rules, ctx);
  if (matched.length === 0) return null;
  return pickSemanticRule(rules, ctx, rng.next());
}

/** 声明期校验（fail-closed）：重复 id / 空 id / 非正权重 / 非法 priority / 无 emit 类型。 */
export function validateSemanticRules(rules: readonly SemanticRule[]): string[] {
  const issues: string[] = [];
  const seen = new Set<string>();
  for (const rule of rules) {
    if (!rule.id) issues.push("语义规则缺少 id");
    else if (seen.has(rule.id)) issues.push(`语义规则 id 重复：${rule.id}`);
    else seen.add(rule.id);
    if (!rule.phase) issues.push(`语义规则缺少 phase：${rule.id}`);
    if (!(Number.isFinite(rule.weight) && rule.weight >= 0)) issues.push(`语义规则权重非法：${rule.id}`);
    if (rule.priority !== undefined && !Number.isFinite(rule.priority)) issues.push(`语义规则优先级非法：${rule.id}`);
    if (!rule.emit || !rule.emit.type) issues.push(`语义规则缺少 emit.type：${rule.id}`);
    if (rule.count !== undefined && typeof rule.count === "number" && !(Number.isFinite(rule.count) && rule.count >= 0)) {
      issues.push(`语义规则 count 非法：${rule.id}`);
    }
  }
  return issues;
}
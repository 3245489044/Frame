/**
 * loc 规则绑定：把 JSON 声明变成 scene-framework 的过程化规则。
 *
 * 这是「配方可 JSON 化」的关键一步：核心包保持函数式规则（零 I/O、零序列化负担），
 * 绑定层负责把字面量 / 按序参数表 / 命名自定义规则翻译成闭包。
 *
 * 纪律：
 * - params 只接受字面量对象，合并 loc 参数后交给 planner；不做表达式求值、不做 eval。
 * - custom 只按 ruleId 引用代码侧注册表，未注册即失败，不猜。
 */

import type {
  CustomLocRule,
  LineLocRule,
  LocContext,
  ProceduralLocRule,
  ScatterLocRule,
  SeriesLocRule,
} from "scene-framework";
import { SceneBakeError } from "../errors.js";
import type { LocRuleDecl } from "./schema.js";

export interface CustomPlacement {
  position: { x: number; y: number; z: number };
  yaw?: number;
  params?: Record<string, unknown>;
  tags?: string[];
}

export type CustomLocRegistry = Readonly<
  Record<
    string,
    (index: number, ctx: LocContext, params: Readonly<Record<string, unknown>>) => CustomPlacement | null
  >
>;

export interface LocRuleIssue {
  code: string;
  message: string;
  loc: string;
  path: string;
}

function isVec3Tuple(value: unknown): boolean {
  return (
    Array.isArray(value) &&
    value.length === 3 &&
    value.every((item) => typeof item === "number" && Number.isFinite(item))
  );
}

function isPair(value: unknown): boolean {
  return (
    Array.isArray(value) &&
    value.length === 2 &&
    value.every((item) => typeof item === "number" && Number.isFinite(item))
  );
}

/** 结构校验：返回 issue 列表，不抛异常（供 scene.validate 统一收集诊断）。 */
export function validateLocRules(
  decls: Readonly<Record<string, LocRuleDecl>> | undefined,
  custom: CustomLocRegistry,
): LocRuleIssue[] {
  const issues: LocRuleIssue[] = [];
  if (!decls) return issues;

  for (const [loc, rule] of Object.entries(decls)) {
    const path = `locRules.${loc}`;
    if (!rule || typeof rule !== "object") {
      issues.push({ code: "recipe/loc-rule-invalid", message: `loc 规则不是对象: ${loc}`, loc, path });
      continue;
    }
    if (rule.paramsByIndex) {
      for (const key of Object.keys(rule.paramsByIndex)) {
        if (!/^\d+$/.test(key)) {
          issues.push({
            code: "recipe/loc-rule-invalid",
            message: `paramsByIndex 的键必须是十进制序号: ${loc}.${key}`,
            loc,
            path: `${path}.paramsByIndex.${key}`,
          });
        }
      }
    }
    switch (rule.type) {
      case "line":
        if (!isVec3Tuple(rule.from) || !isVec3Tuple(rule.to)) {
          issues.push({ code: "recipe/loc-rule-invalid", message: `line 规则 from/to 必须是三元组: ${loc}`, loc, path });
        }
        if (rule.count !== undefined && !(Number.isInteger(rule.count) && rule.count > 0)) {
          issues.push({ code: "recipe/loc-rule-invalid", message: `line.count 必须是正整数: ${loc}`, loc, path });
        }
        if (rule.spacing !== undefined && !(typeof rule.spacing === "number" && rule.spacing > 0)) {
          issues.push({ code: "recipe/loc-rule-invalid", message: `line.spacing 必须为正数: ${loc}`, loc, path });
        }
        break;
      case "series":
        if (!isVec3Tuple(rule.origin) || !isVec3Tuple(rule.step)) {
          issues.push({ code: "recipe/loc-rule-invalid", message: `series 规则 origin/step 必须是三元组: ${loc}`, loc, path });
        }
        if (!(Number.isInteger(rule.count) && rule.count > 0)) {
          issues.push({ code: "recipe/loc-rule-invalid", message: `series.count 必须是正整数: ${loc}`, loc, path });
        }
        break;
      case "scatter":
        if (!(Number.isInteger(rule.count) && rule.count > 0)) {
          issues.push({ code: "recipe/loc-rule-invalid", message: `scatter.count 必须是正整数: ${loc}`, loc, path });
        }
        if (!isPair(rule.min) || !isPair(rule.max)) {
          issues.push({ code: "recipe/loc-rule-invalid", message: `scatter min/max 必须是二元组: ${loc}`, loc, path });
        } else if (rule.min[0] > rule.max[0] || rule.min[1] > rule.max[1]) {
          issues.push({ code: "recipe/loc-rule-invalid", message: `scatter 的 min 不能大于 max: ${loc}`, loc, path });
        }
        if (rule.yaw !== undefined && !isPair(rule.yaw)) {
          issues.push({ code: "recipe/loc-rule-invalid", message: `scatter.yaw 必须是二元组: ${loc}`, loc, path });
        }
        break;
      case "custom":
        if (!rule.ruleId || typeof rule.ruleId !== "string") {
          issues.push({ code: "recipe/loc-rule-invalid", message: `custom 规则缺少 ruleId: ${loc}`, loc, path });
        } else if (!(rule.ruleId in custom)) {
          issues.push({
            code: "recipe/loc-rule-unknown-custom",
            message: `未注册的自定义 loc 规则: ${rule.ruleId}（已注册: ${Object.keys(custom).join(", ") || "无"}）`,
            loc,
            path,
          });
        }
        if (!(Number.isInteger(rule.count) && rule.count > 0)) {
          issues.push({ code: "recipe/loc-rule-invalid", message: `custom.count 必须是正整数: ${loc}`, loc, path });
        }
        break;
      default: {
        const unknown: never = rule;
        issues.push({
          code: "recipe/loc-rule-unknown-type",
          message: `未知 loc 规则类型: ${String((unknown as { type?: unknown }).type)}`,
          loc,
          path,
        });
      }
    }
  }

  return issues;
}

function paramsOf(rule: LocRuleDecl, index: number): Record<string, unknown> {
  const base = rule.params ?? {};
  const perIndex = rule.paramsByIndex?.[String(index)] ?? {};
  return { ...base, ...perIndex };
}

/** 绑定为 scene-framework 的过程化规则集合；结构问题直接抛（调用方应先 validate）。 */
export function bindLocRules(
  decls: Readonly<Record<string, LocRuleDecl>> | undefined,
  custom: CustomLocRegistry,
): Readonly<Record<string, ProceduralLocRule>> {
  const issues = validateLocRules(decls, custom);
  if (issues.length > 0) {
    const first = issues[0];
    throw new SceneBakeError(first.code, first.message, { issues });
  }
  if (!decls) return {};

  const rules: Record<string, ProceduralLocRule> = {};
  for (const [loc, rule] of Object.entries(decls)) {
    switch (rule.type) {
      case "line": {
        const line: LineLocRule = {
          type: "line",
          from: rule.from,
          to: rule.to,
          params: (index: number) => paramsOf(rule, index),
          tags: rule.tags ?? [],
        };
        if (rule.count !== undefined) line.count = rule.count;
        if (rule.spacing !== undefined) line.spacing = rule.spacing;
        if (rule.centered !== undefined) line.centered = rule.centered;
        if (rule.yaw !== undefined) line.yaw = rule.yaw;
        rules[loc] = line;
        break;
      }
      case "series": {
        const series: SeriesLocRule = {
          type: "series",
          origin: rule.origin,
          step: rule.step,
          count: rule.count,
          params: (index: number) => paramsOf(rule, index),
          tags: rule.tags ?? [],
        };
        if (rule.yaw !== undefined) series.yaw = rule.yaw;
        rules[loc] = series;
        break;
      }
      case "scatter": {
        const scatter: ScatterLocRule = {
          type: "scatter",
          count: rule.count,
          min: rule.min,
          max: rule.max,
          // 随机只来自 ctx.seed；params 不消费 rng，保证「同 seed 同结果」可审计。
          params: (index: number) => paramsOf(rule, index),
          tags: rule.tags ?? [],
        };
        if (rule.y !== undefined) scatter.y = rule.y;
        if (rule.yaw !== undefined) scatter.yaw = rule.yaw;
        rules[loc] = scatter;
        break;
      }
      case "custom": {
        const resolver = custom[rule.ruleId];
        const customRule: CustomLocRule = {
          type: "custom",
          count: rule.count,
          place: (index: number, ctx: LocContext) => {
            const placed = resolver(index, ctx, paramsOf(rule, index));
            if (!placed) return null;
            const result: {
              position: { x: number; y: number; z: number };
              yaw?: number;
              params?: Record<string, unknown>;
              tags?: string[];
            } = { position: placed.position };
            if (placed.yaw !== undefined) result.yaw = placed.yaw;
            if (placed.params !== undefined) result.params = placed.params;
            if (placed.tags !== undefined) result.tags = placed.tags;
            return result;
          },
        };
        rules[loc] = customRule;
        break;
      }
    }
  }

  return rules;
}

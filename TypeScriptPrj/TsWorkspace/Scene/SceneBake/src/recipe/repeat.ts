/**
 * 声明式阵列展开：template + 多维循环 → nodes / matrix / locs。
 *
 * 设计目标是「逻辑可读」而不是省字节：集装箱的 34 根加强筋、4 根角柱、
 * 8 个角件本来是一条规则；展开发生在装载期，配方里保留的是规则本身。
 * 展开结果必须确定：循环顺序按 JSON 键序，数字格式固定，不使用随机。
 */

import type { SceneDecl } from "scene-framework";
import { SceneBakeError } from "../errors.js";
import { evaluateVariableExpression } from "./derive.js";
import type { RepeatDecl, RepeatLoopDecl } from "./schema.js";

const MAX_COMBINATIONS = 1024;

function formatNumber(value: number): string {
  if (!Number.isFinite(value)) {
    throw new SceneBakeError("repeat/value-invalid", `循环值不是有限数: ${String(value)}`, { value });
  }
  return Object.is(value, -0) ? "0" : String(value);
}

function loopValues(name: string, loop: RepeatLoopDecl, vars: Record<string, number>): number[] {
  if (Array.isArray(loop)) {
    const values = loop as readonly number[];
    if (values.length === 0) {
      throw new SceneBakeError("repeat/loop-empty", `repeat 循环 ${name} 的 values 不能为空`, { name });
    }
    return values.map((value) => {
      if (!Number.isFinite(value)) {
        throw new SceneBakeError("repeat/value-invalid", `repeat 循环 ${name} 含非有限数`, { name, value });
      }
      return value;
    });
  }

  const spec = loop as Exclude<RepeatLoopDecl, readonly number[]>;
  if (Array.isArray(spec.values)) {
    if (spec.values.length === 0) {
      throw new SceneBakeError("repeat/loop-empty", `repeat 循环 ${name} 的 values 不能为空`, { name });
    }
    return spec.values.map((value) => {
      if (!Number.isFinite(value)) {
        throw new SceneBakeError("repeat/value-invalid", `repeat 循环 ${name} 含非有限数`, { name, value });
      }
      return value;
    });
  }

  const start = spec.start ?? 0;
  const step = spec.step ?? 1;
  const rawCount = spec.count;
  if (rawCount === undefined) {
    throw new SceneBakeError("repeat/loop-invalid", `repeat 循环 ${name} 需要 values 或 count`, { name });
  }
  const count =
    typeof rawCount === "string" ? evaluateVariableExpression(rawCount, vars) : Number(rawCount);
  if (!Number.isInteger(count) || count <= 0) {
    throw new SceneBakeError("repeat/loop-invalid", `repeat 循环 ${name} 的 count 必须是正整数: ${String(rawCount)}`, {
      name,
      count,
    });
  }
  if (!Number.isFinite(start) || !Number.isFinite(step) || step === 0) {
    throw new SceneBakeError("repeat/loop-invalid", `repeat 循环 ${name} 的 start/step 非法`, { name, start, step });
  }
  return Array.from({ length: count }, (_, index) => start + index * step);
}

interface Combination {
  readonly [name: string]: number;
}

function combinations(
  entries: readonly (readonly [string, number[]])[],
  index = 0,
  current: Combination = {},
): Combination[] {
  if (index >= entries.length) return [current];
  const [name, values] = entries[index] as readonly [string, number[]];
  const result: Combination[] = [];
  for (const value of values) {
    for (const rest of combinations(entries, index + 1, { ...current, [name]: value })) {
      result.push({ ...rest, [name]: value });
      if (result.length > MAX_COMBINATIONS) {
        throw new SceneBakeError(
          "repeat/too-many",
          `repeat 展开超过 ${MAX_COMBINATIONS} 项，请拆成多个规则`,
          { name },
        );
      }
    }
  }
  return result;
}

function replacePlaceholders(source: string, combo: Combination, expression: boolean): string {
  const result = source.replace(/\{([A-Za-z0-9_-]+)\}/g, (_match, key: string) => {
    const value = combo[key];
    if (value === undefined) {
      throw new SceneBakeError("repeat/placeholder-missing", `repeat 模板引用了不存在的循环维: {${key}}`, {
        key,
        available: Object.keys(combo),
      });
    }
    const text = formatNumber(value);
    // 表达式里负数/运算必须带括号，避免 `-1 * x` 在拼接后改变结合顺序。
    return expression ? `(${text})` : text;
  });
  return result;
}

/**
 * 把字符串形式的算式尽量压成数字。只有 `@var.*` 的表达式可以在此求值；
 * 引用节点参数的表达式留到 derive 层（它知道节点依赖顺序）。
 */
function collapseExpression(source: string, vars: Record<string, number>): number | string {
  if (!/[@{}()0-9.+\-*/]/.test(source) || /[A-Za-z_]/.test(source.replace(/@var\.[A-Za-z0-9_-]+/g, ""))) {
    return source;
  }
  try {
    return evaluateVariableExpression(source, vars);
  } catch {
    return source;
  }
}

function substitute(value: unknown, combo: Combination, vars: Record<string, number>, expression: boolean): unknown {
  if (typeof value === "string") {
    const replaced = replacePlaceholders(value, combo, expression);
    return expression ? collapseExpression(replaced, vars) : replaced;
  }
  if (Array.isArray(value)) {
    return value.map((item) => substitute(item, combo, vars, expression));
  }
  if (value !== null && typeof value === "object") {
    const result: Record<string, unknown> = {};
    for (const [key, item] of Object.entries(value as Record<string, unknown>)) {
      result[key] = substitute(item, combo, vars, expression);
    }
    return result;
  }
  return value;
}

export interface ExpandRepeatResult {
  readonly decl: SceneDecl;
  /** 展开出的节点数，用于报告与测试（0 表示没用 repeat）。 */
  readonly count: number;
}

/**
 * 把 `recipe.repeat` 展开进 `decl`。重复 id/loc 直接报错，不静默覆盖：
 * 覆盖会让「少了一个零件」变成看不见的 bug。
 */
export function expandRepeats(
  decl: SceneDecl,
  repeats: readonly RepeatDecl[] | undefined,
  vars: Record<string, number> = {},
): ExpandRepeatResult {
  if (!repeats || repeats.length === 0) return { decl, count: 0 };

  const nodes = [...decl.nodes];
  const matrix = { ...((decl.matrix ?? {}) as unknown as Record<string, unknown>) };
  const locs = { ...(decl.locs as unknown as Record<string, unknown>) };
  const nodeIds = new Set(nodes.map((node) => node.id));
  const locIds = new Set(Object.keys(locs));
  let count = 0;

  for (const repeat of repeats) {
    const entries = Object.entries(repeat.loops ?? {});
    if (entries.length === 0) {
      throw new SceneBakeError("repeat/loop-invalid", `repeat ${repeat.id} 缺少 loops`, { id: repeat.id });
    }
    const loops = entries.map(([name, loop]) => [name, loopValues(name, loop, vars)] as const);
    const combos = combinations(loops);

    for (const combo of combos) {
      const id = replacePlaceholders(repeat.id, combo, false);
      const loc = replacePlaceholders(repeat.loc ?? repeat.id, combo, false);
      if (nodeIds.has(id)) {
        throw new SceneBakeError("repeat/duplicate-node", `repeat 展开出重复节点 id: ${id}`, { id });
      }
      const matrixKey = `m.${loc}`;
      if (locIds.has(loc) || matrix[matrixKey] !== undefined) {
        throw new SceneBakeError("repeat/duplicate-loc", `repeat 展开出重复 loc: ${loc}`, { loc });
      }

      const transform = substitute(repeat.matrix ?? {}, combo, vars, true) as Record<string, unknown>;
      matrix[matrixKey] = transform;
      locs[loc] = { at: matrixKey };
      nodes.push({
        id,
        loc,
        kind: repeat.kind,
        ...(repeat.params
          ? { params: substitute(repeat.params, combo, vars, true) as Record<string, unknown> }
          : {}),
        ...(repeat.tags ? { tags: [...repeat.tags] } : {}),
      });
      nodeIds.add(id);
      locIds.add(loc);
      count += 1;
    }
  }

  return { decl: { ...decl, matrix, locs, nodes } as unknown as SceneDecl, count };
}

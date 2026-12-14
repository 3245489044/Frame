/**
 * 参数审计（param audit）——把「拼错的参数名 / 写错类型的值」从沉默变成计划期诊断。
 *
 * 为什么需要这一层：参数读取器是**宽松**的——读不到的键就用自己的缺省值，多写的键没人看。
 * 于是 `sides` 写到 `lathe` 上（`lathe` 的环向参数叫 `segments`）不会报错，只会让「改了密度
 * 没变化」；把 `segments` 写成字符串 `"48"` 也只会在几何首次成型时才炸。这类错误的表现是
 * **几何看着不对**，归因方向天然跑偏（去调形状、调半径、调站数），是配方里最贵的一类坑。
 *
 * 判据来自**唯一真源**：每个 kind 的参数表就在 `content/props/<kind>.ts` 的 `schema.params`
 * 里，本模块只做两件事：
 *   1. 键名差集（`recipe/param-unknown`）；
 *   2. 类型粗检（`recipe/param-type`）——把 `type` 字段里的联合写法解析成可判的形态。
 * 不复制任何参数名、也不另立一份类型表：新增参数时不需要到这里再登记，那正是这类检查最
 * 容易腐化的地方。
 *
 * 边界（宁可漏报也不误报）：
 * - 只看节点 `params` 的**顶层键**。嵌套对象（`profile` / `section` / `pleats`）是某个键的
 *   取值，不参与匹配；`solidSet.parts[]` 这类「参数里的节点数组」同理不看。
 * - 值为 `null` / `undefined` 一律视为「没写」，不报类型问题（显式关掉是常见写法）。
 * - 声明层的通用键（`mirror`）对所有 kind 合法，单独放行。
 * - 点列类参数（`profile` / `spine` / `outline`）允许写成**描述对象**（曲线/段/公式），
 *   判据是「对象的键全在 `SPEC_KEYS` 里」——这样 `profile` 既能是 `[[r,y]]` 也能是
 *   `{kind:"segments"}`，不必为每个键维护白名单。
 * - 解析不出来的类型写法（`必填` / `同 arcStartDeg` / `不` 这类中文说明）不求值，直接跳过。
 */

import type { Diagnostic } from "scene-framework";
import type { PropParamSchema } from "../../content/props/shared.js";

/** 不属于任何单个 kind、但写在 `params` 里合法的声明层键。 */
const DECL_LAYER_KEYS: ReadonlySet<string> = new Set(["mirror"]);

/** 「曲线 / 段 / 公式」描述对象允许出现的键（用于放行点列参数的另一种写法）。 */
const SPEC_KEYS: ReadonlySet<string> = new Set([
  "kind",
  "curve",
  "points",
  "start",
  "segments",
  "type",
  "to",
  "via",
  "c1",
  "c2",
  "samples",
  "maxSagitta",
  "continuity",
  "arcLength",
  "axis",
  "closed",
  "method",
]);

export interface ParamAuditNode {
  readonly id?: string;
  readonly kind?: string;
  readonly params?: unknown;
}

type Alt =
  | { readonly kind: "number" }
  | { readonly kind: "string" }
  | { readonly kind: "boolean" }
  | { readonly kind: "object" }
  | { readonly kind: "array"; readonly item: Alt | { readonly kind: "any" } | null }
  | { readonly kind: "tuple" }
  | { readonly kind: "literal"; readonly value: string };

/** 把 schema 的 `type` 字段解析成若干可判形态；不认识的写法退化成 `null`（= 不检查）。 */
function parseAlternatives(type: string): Alt[] | null {
  const parts = type.split("|").map((item) => item.trim()).filter((item) => item.length > 0);
  const alternatives: Alt[] = [];
  for (const part of parts) {
    const parsed = parseOne(part);
    if (parsed === null) return null; // 有一支看不懂就整个参数不查，避免误报
    alternatives.push(parsed);
  }
  return alternatives.length === 0 ? null : alternatives;
}

function parseOne(part: string): Alt | null {
  const literal = /^"([^"]*)"$/.exec(part);
  if (literal) return { kind: "literal", value: literal[1]! };
  if (/^[A-Za-z]{2,}$/.test(part)) {
    if (part === "number") return { kind: "number" };
    if (part === "string") return { kind: "string" };
    if (part === "boolean") return { kind: "boolean" };
    if (part === "object") return { kind: "object" };
    return null;
  }
  if (part.endsWith("[]")) {
    const base = part.slice(0, -2).trim();
    if (base === "number") return { kind: "array", item: { kind: "number" } };
    if (base === "object") return { kind: "array", item: { kind: "object" } };
    if (base.startsWith("[") && base.endsWith("]")) return { kind: "array", item: { kind: "tuple" } };
    if (base.startsWith("{") && base.endsWith("}")) return { kind: "array", item: { kind: "object" } };
    return { kind: "array", item: null };
  }
  if (part.startsWith("[") && part.endsWith("]")) return { kind: "tuple" };
  if (part.startsWith("{") && part.endsWith("}")) return { kind: "object" };
  return null;
}

function matches(value: unknown, alt: Alt): boolean {
  switch (alt.kind) {
    case "number":
      return typeof value === "number" && Number.isFinite(value);
    case "string":
      return typeof value === "string";
    case "boolean":
      return typeof value === "boolean";
    case "object":
      return typeof value === "object" && value !== null && !Array.isArray(value);
    case "literal":
      return value === alt.value;
    case "tuple":
      // 定点元组：`[x,y,z]` 这类，只要求「是个全数字数组」，长度交给读取器判（各 kind 下限不同）。
      return Array.isArray(value) && value.every((item) => typeof item === "number" && Number.isFinite(item));
    case "array": {
      if (!Array.isArray(value)) return false;
      if (alt.item === null || alt.item.kind === "any") return true;
      return value.every((item) => matches(item, alt.item as Alt));
    }
  }
}

/** 值是否是「曲线 / 段 / 公式」描述对象（点列参数的另一种写法）。 */
function isSpecObject(value: unknown): boolean {
  if (typeof value !== "object" || value === null || Array.isArray(value)) return false;
  const keys = Object.keys(value as Record<string, unknown>);
  if (keys.length === 0) return false;
  return keys.every((key) => SPEC_KEYS.has(key));
}

function describe(value: unknown): string {
  if (value === null) return "null";
  if (Array.isArray(value)) return `数组(${value.length})`;
  if (typeof value === "string") return `字符串 "${value}"`;
  if (typeof value === "number") return `数字 ${value}`;
  if (typeof value === "boolean") return `布尔 ${String(value)}`;
  if (typeof value === "object") return "对象";
  return typeof value;
}

/**
 * 逐节点比对参数名与类型，返回诊断（不抛错：调用方决定严重级别）。
 *
 * 两类诊断都是 `error`——它们在烘焙里就是**静默失效**，不该被当成「风格建议」。
 */
export function auditParamNames(
  nodes: readonly ParamAuditNode[],
  schemas: readonly PropParamSchema[],
): Diagnostic[] {
  const known = new Map<string, Map<string, string>>();
  for (const schema of schemas) {
    const table = new Map<string, string>();
    for (const item of schema.params) {
      // schema 里偶尔把两个参数写在一行（`capStart/capEnd`）：两半都认，免得把合法写法判成未知。
      for (const name of item.name.split("/").map((piece) => piece.trim())) {
        if (name.length > 0) table.set(name, item.type);
      }
    }
    known.set(schema.kind, table);
  }

  const diagnostics: Diagnostic[] = [];
  for (const [index, node] of nodes.entries()) {
    const kind = node.kind;
    if (!kind) continue;
    const table = known.get(kind);
    if (!table) continue;
    const params = node.params;
    if (!params || typeof params !== "object" || Array.isArray(params)) continue;
    const name = node.id ?? `#${index}`;
    const record = params as Record<string, unknown>;

    const unknown = Object.keys(record)
      .filter((key) => !table.has(key) && !DECL_LAYER_KEYS.has(key))
      .sort();
    if (unknown.length > 0) {
      const suggestions = unknown.map((key) => {
        const near = closestName(key, table.keys());
        return near === null ? key : `${key}（是不是 "${near}"？）`;
      });
      diagnostics.push({
        severity: "error",
        code: "recipe/param-unknown",
        message: `node.${name}.${kind}: 不认识的参数 ${suggestions.join("、")}；该 kind 支持 ${[...table.keys()].sort().join(" / ")}`,
        path: `node.${name}.params`,
      });
    }

    for (const [key, value] of Object.entries(record)) {
      const type = table.get(key);
      if (type === undefined) continue;
      if (value === null || value === undefined) continue;
      const alternatives = parseAlternatives(type);
      if (alternatives === null) continue;
      if (alternatives.some((alt) => matches(value, alt))) continue;
      // 点列参数的另一种写法（曲线/段/公式对象）放行。
      if (isSpecObject(value) && alternatives.some((alt) => alt.kind === "array" || alt.kind === "tuple")) continue;
      diagnostics.push({
        severity: "error",
        code: "recipe/param-type",
        message: `node.${name}.${kind}: 参数 ${key} 应为 ${type}，实际 ${describe(value)}`,
        path: `node.${name}.params.${key}`,
      });
    }
  }
  return diagnostics;
}

/**
 * 找一个「编辑距离足够近」的已知参数名做提示。
 *
 * 只用于把报错写得能直接照抄：`sides` → `segments` 这种跨词形的不该硬猜（距离太远就不提示），
 * `samples` → `sample` 这种一两个字符的才提示。宁可不提示，也不给错的建议。
 */
function closestName(key: string, candidates: Iterable<string>): string | null {
  let best: string | null = null;
  let bestDistance = Infinity;
  for (const candidate of candidates) {
    const distance = editDistance(key.toLowerCase(), candidate.toLowerCase());
    if (distance < bestDistance) {
      bestDistance = distance;
      best = candidate;
    }
  }
  const limit = Math.max(1, Math.floor(key.length / 3));
  return best !== null && bestDistance <= limit ? best : null;
}

function editDistance(a: string, b: string): number {
  const rows = a.length + 1;
  const columns = b.length + 1;
  let previous = Array.from({ length: columns }, (_unused, index) => index);
  for (let i = 1; i < rows; i++) {
    const current = [i];
    for (let j = 1; j < columns; j++) {
      const cost = a[i - 1] === b[j - 1] ? 0 : 1;
      current[j] = Math.min(previous[j]! + 1, current[j - 1]! + 1, previous[j - 1]! + cost);
    }
    previous = current;
  }
  return previous[columns - 1]!;
}

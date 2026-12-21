/**
 * 参数审计（param audit）——把「拼错的参数名 / 写错类型的值」从沉默变成计划期诊断。
 *
 * 为什么需要这一层：参数读取器是**宽松**的——读不到的键就用自己的缺省值，多写的键没人看。
 * 于是 `sides` 写到 `lathe` 上（`lathe` 的环向参数叫 `segments`）不会报错，只会让「改了密度
 * 没变化」；把 `segments` 写成字符串 `"48"` 也只会在几何首次成型时才炸。这类错误的表现是
 * **几何看着不对**，归因方向天然跑偏（去调形状、调半径、调站数），是配方里最贵的一类坑。
 *
 * 判据来自**唯一真源**：每个 kind 的参数表就在 `content/props/<kind>.ts` 的 `schema.params`
 * 里；类型解析与匹配已统一到 `scene-framework` 的 `ir/schema`（`parseFieldType` / `matchesFieldType`），
 * 本模块只做三件事：
 *   1. 键名差集（`recipe/param-unknown`）；
 *   2. 类型粗检（`recipe/param-type`）——按结构化 `FieldType` 判定；
 *   3. 声明层通用栈的校验：`ops`（唯一声明源 `readOps`）、`parts[i].ops`、
 *      `modifiers`（唯一声明源 `readExplicitModifiers`）。
 *
 * 边界（宁可漏报也不误报）：
 * - 节点 `params` 顶层键按 schema 查；`parts[]` 这类「参数里的节点数组」单独按 `ops` 真源审计，
 *   其余嵌套对象（`profile` / `section` / `pleats`）不参与匹配。
 * - 值为 `null` / `undefined` 一律视为「没写」，不报类型问题（显式关掉是常见写法）。
 * - 声明层的通用键（`mirror` / `ops` / `modifiers`）对所有 kind 合法，单独放行。
 * - 点列类参数（`profile` / `spine` / `outline`）允许写成**描述对象**（曲线/段/公式），
 *   判据是「对象的键全在 `SPEC_KEYS` 里」——这样 `profile` 既能是 `[[r,y]]` 也能是
 *   `{kind:"segments"}`，不必为每个键维护白名单。
 * - 解析不出来的类型写法（`必填` / `同 arcStartDeg` / `不` 这类中文说明）不求值，直接跳过。
 */

import type { Diagnostic, FieldType } from "scene-framework";
import { describeFieldValue, matchesFieldType, parseFieldType } from "scene-framework";
import type { PropParamSchema } from "../../content/props/shared.js";
import { isSceneBakeError } from "../../errors.js";
import { readOps } from "../ops/ops.js";
import { MODIFIERS_PARAM, readExplicitModifiers } from "../modifiers/stack.js";

/** 不属于任何单个 kind、但写在 `params` 里合法的声明层键（`ops` = 通用算子栈，`modifiers` = 修改器栈）。 */
const DECL_LAYER_KEYS: ReadonlySet<string> = new Set(["mirror", "ops", MODIFIERS_PARAM]);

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

/** 值是否是「曲线 / 段 / 公式」描述对象（点列参数的另一种写法）。 */
function isSpecObject(value: unknown): boolean {
  if (typeof value !== "object" || value === null || Array.isArray(value)) return false;
  const keys = Object.keys(value as Record<string, unknown>);
  if (keys.length === 0) return false;
  return keys.every((key) => SPEC_KEYS.has(key));
}

function acceptsSpecObject(type: FieldType): boolean {
  if (type.kind === "array" || type.kind === "tuple") return true;
  if (type.kind === "union") return type.options.some((option) => acceptsSpecObject(option));
  return false;
}

interface SchemaField {
  readonly type: FieldType | null;
  readonly typeText: string;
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
  const known = new Map<string, Map<string, SchemaField>>();
  for (const schema of schemas) {
    const table = new Map<string, SchemaField>();
    for (const item of schema.params) {
      // schema 里偶尔把两个参数写在一行（`capStart/capEnd`）：两半都认，免得把合法写法判成未知。
      for (const name of item.name.split("/").map((piece) => piece.trim())) {
        if (name.length > 0) {
          table.set(name, { type: parseFieldType(item.type), typeText: item.type });
        }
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
      const field = table.get(key);
      if (field === undefined || field.type === null) continue;
      if (value === null || value === undefined) continue;
      if (matchesFieldType(value, field.type)) continue;
      // 点列参数的另一种写法（曲线/段/公式对象）放行。
      if (isSpecObject(value) && acceptsSpecObject(field.type)) continue;
      diagnostics.push({
        severity: "error",
        code: "recipe/param-type",
        message: `node.${name}.${kind}: 参数 ${key} 应为 ${field.typeText}，实际 ${describeFieldValue(value)}`,
        path: `node.${name}.params.${key}`,
      });
    }

    // 通用算子栈 `ops`：对所有 kind 合法（DECL_LAYER_KEYS），但内容按唯一声明源 readOps 校验
    // （未知算子 / 越界 levels / 拼错键都在计划期就报，不让它拖到几何首次成型时）。
    if (record["ops"] !== undefined && record["ops"] !== null) {
      try {
        const nodeOps = readOps(record, `node.${name}.ops`);
        // 生成式 sweep（P2-0c）：带 parts 的 kind（solidSet）节点级 ops 逐零件施加，
        // 节点级 sweep 会把每个零件替换成同一条扫掠体 → 计划期拒绝（只允许 parts[i].ops.sweep）。
        if (nodeOps?.sweep && Array.isArray(record["parts"])) {
          diagnostics.push({
            severity: "error",
            code: "recipe/param-type",
            message: `node.${name}.${kind}: ops.sweep 是生成式算子，只能写在 parts[i].ops（零件级）；节点级 sweep 会把每个零件替换成同一扫掠体`,
            path: `node.${name}.params.ops`,
          });
        }
      } catch (error) {
        if (isSceneBakeError(error)) {
          diagnostics.push({
            severity: "error",
            code: "recipe/param-type",
            message: `node.${name}.${kind}: ${error.message}`,
            path: `node.${name}.params.ops`,
          });
        } else {
          throw error;
        }
      }
    }

    // 修改器栈 `modifiers`：与 kind 正交的通用键，按唯一声明源 readExplicitModifiers 校验。
    if (record[MODIFIERS_PARAM] !== undefined && record[MODIFIERS_PARAM] !== null) {
      try {
        readExplicitModifiers(record, `node.${name}.modifiers`);
      } catch (error) {
        if (isSceneBakeError(error)) {
          diagnostics.push({
            severity: "error",
            code: "recipe/param-type",
            message: `node.${name}.${kind}: ${error.message}`,
            path: `node.${name}.params.${MODIFIERS_PARAM}`,
          });
        } else {
          throw error;
        }
      }
    }

    // 零件级算子栈（P2-0b）：`parts[i].ops`（solidSet 是当前唯一带 `parts` 数组的 kind，其零件发射器
    // 读它；「对象数组的 items 键名」统一叫 `parts`，与 `parts` 参数同名）。同一真源 readOps，
    // 未知算子 / 越界 levels / 拼错键同样在计划期就报。
    const parts = record["parts"];
    if (Array.isArray(parts)) {
      parts.forEach((item, partIndex) => {
        if (!item || typeof item !== "object" || Array.isArray(item)) return;
        const part = item as Record<string, unknown>;
        if (part["ops"] === undefined || part["ops"] === null) return;
        try {
          readOps(part, `node.${name}.parts[${partIndex}].ops`);
        } catch (error) {
          if (isSceneBakeError(error)) {
            diagnostics.push({
              severity: "error",
              code: "recipe/param-type",
              message: `node.${name}.${kind}: ${error.message}`,
              path: `node.${name}.params.parts[${partIndex}].ops`,
            });
          } else {
            throw error;
          }
        }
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
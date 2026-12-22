/**
 * 紧凑行契约的投影与生成（IR 内核 · contract）。
 *
 * 真源只有 `rowContracts.ts` 一处；本模块提供：
 *   - 契约查询（`rowContractOf` / `listRowContracts` / `rowCodes`）；
 *   - Mudules 纯 JS 镜像的渲染器 `renderMudulesPrimitiveMirror()`——输出
 *     `Product/Mudules/decl-prop/src/contract/primitives.generated.mjs` 的完整源码，
 *     由 drift 测试对拍「生成结果 == 仓库内文件」，禁止手改镜像；
 *   - 行 schema 的投影函数（`projectRowKindSchema` / `projectRowExtraSchema`），
 *     供 `assembly/rowSchema.ts` 以原有导出名/类型暴露，消费方零改动。
 */

import {
  ROW_CONTRACTS,
  ROW_PENDING_PROPS,
  ROW_UNIVERSAL_EXTRA,
  type RowContract,
  type RowExtraContract,
  type RowKind,
} from "./rowContracts.js";
import { QUALITY_GATE } from "../../geometry/quality.js";

export * from "./rowContracts.js";
export * from "./opsContracts.js";

/** 按行码取契约；未知行码返回 undefined。 */
export function rowContractOf(code: string): RowContract | undefined {
  return (ROW_CONTRACTS as Record<string, RowContract | undefined>)[code];
}

/** 已开放契约清单（键序 = 行码序）。 */
export function listRowContracts(): readonly RowContract[] {
  return Object.values(ROW_CONTRACTS);
}

/** 已开放行码清单（保序）。 */
export function rowCodes(): readonly RowKind[] {
  return Object.keys(ROW_CONTRACTS) as RowKind[];
}

/** 节点语言原语词表（由契约 `spec` 字段按首次出现顺序导出）。 */
export function specPrimNames(): readonly string[] {
  return [...new Set(listRowContracts().map((contract) => contract.spec))];
}

/** 类别枚举（由契约 `category` 字段按首次出现顺序导出）。 */
export function primitiveCategoryNames(): readonly string[] {
  return [...new Set(listRowContracts().map((contract) => contract.category))];
}

/** 行码 → 规范算子名（由契约 `op` 字段导出）。 */
export function codeToOpMap(): Readonly<Record<string, string>> {
  const map: Record<string, string> = {};
  for (const contract of listRowContracts()) map[contract.code] = contract.op;
  return Object.freeze(map);
}

/** 通用尾槽键（由 `ROW_UNIVERSAL_EXTRA` 导出）。 */
export function universalExtraKeys(): readonly string[] {
  return ROW_UNIVERSAL_EXTRA.map((extra) => extra.key);
}

function deepFreeze<T>(value: T): T {
  if (value !== null && typeof value === "object" && !Object.isFrozen(value)) {
    Object.freeze(value);
    for (const child of Object.values(value as Record<string, unknown>)) deepFreeze(child);
  }
  return value;
}

/**
 * 投影行层缺省表：`{ [code]: contract.defaults }`（深冻结，键序 = 行码序）。
 * 返回类型保留每个 kind 的字面量缺省形状，`ROW_KIND_SCHEMA.c.bevel` 等精确类型不丢。
 */
export function projectRowKindSchema(): Readonly<{
  readonly [K in RowKind]: (typeof ROW_CONTRACTS)[K]["defaults"];
}> {
  const table: Record<string, unknown> = {};
  for (const contract of listRowContracts()) table[contract.code] = deepFreeze({ ...contract.defaults });
  return Object.freeze(table) as Readonly<{
    readonly [K in RowKind]: (typeof ROW_CONTRACTS)[K]["defaults"];
  }>;
}

/** 投影尾槽 extra 字典：`{ [code]: contract.extras }`（深冻结，键序 = 行码序）。 */
export function projectRowExtraSchema(): Readonly<{ readonly [K in RowKind]: readonly RowExtraContract[] }> {
  const table: Record<string, unknown> = {};
  for (const contract of listRowContracts()) table[contract.code] = deepFreeze(contract.extras.map((extra) => ({ ...extra })));
  return Object.freeze(table) as Readonly<{ readonly [K in RowKind]: readonly RowExtraContract[] }>;
}

// ─── Mudules 纯 JS 镜像渲染（唯一生成器，勿在别处手写第二份）──────────────

function indent(text: string, spaces: number): string {
  const pad = " ".repeat(spaces);
  return text
    .split("\n")
    .map((line) => (line.length > 0 ? pad + line : line))
    .join("\n");
}

function renderValue(value: unknown, level: number): string {
  if (Array.isArray(value)) {
    if (value.length === 0) return "[]";
    const pad = " ".repeat(level + 2);
    const end = " ".repeat(level);
    return `[\n${value.map((item) => `${pad}${renderValue(item, level + 2)}`).join(",\n")},\n${end}]`;
  }
  if (value !== null && typeof value === "object") {
    const entries = Object.entries(value as Record<string, unknown>);
    if (entries.length === 0) return "{}";
    const pad = " ".repeat(level + 2);
    const end = " ".repeat(level);
    return `{\n${entries.map(([key, item]) => `${pad}${JSON.stringify(key)}: ${renderValue(item, level + 2)}`).join(",\n")},\n${end}}`;
  }
  return JSON.stringify(value);
}

function primitiveMirrorEntry(contract: RowContract): Record<string, unknown> {
  const { extras: _extras, ...entry } = contract;
  return entry;
}

/**
 * 渲染 Mudules 侧的纯 JS 镜像源码（`primitives.generated.mjs`）。
 * 纯函数、确定性：同输入必得同字节；CLI 与 drift 测试共用这一份渲染器。
 */
export function renderMudulesPrimitiveMirror(): string {
  const contracts = listRowContracts();
  const primitiveRows = contracts
    .map((contract) => `  ${JSON.stringify(contract.code)}: ${indent(renderValue(primitiveMirrorEntry(contract), 2), 2)},`)
    .join("\n");
  const pendingRows = ROW_PENDING_PROPS.map((pending) => `  ${renderValue(pending, 2)},`).join("\n");
  return [
    "/**",
    " * 声明道具/构件模块（decl-prop）· 原语槽位契约 —— 自动生成文件，勿手改。",
    " *",
    " * 真源：Frame/TypeScriptPrj/TsWorkspace/Scene/SceneFramework/src/ir/contract/rowContracts.ts",
    " * 生成：SceneFramework `npm run gen:contracts`（渲染器 renderMudulesPrimitiveMirror）。",
    " * 改契约请改真源并重新生成；SceneBake.Tests/contract-drift.test.ts 会校验本文件未被手改。",
    " *",
    " * 形状：code（行码）↔ spec（节点语言原语）↔ prop（SceneBake 注册 kind）。",
    " */",
    "",
    `export const SPEC_PRIMS = Object.freeze(${renderValue(specPrimNames(), 0)});`,
    "",
    `export const PRIMITIVE_CATEGORIES = Object.freeze(${renderValue(primitiveCategoryNames(), 0)});`,
    "",
    `export const LEGACY_CODE_TO_OP = Object.freeze(${renderValue(codeToOpMap(), 0)});`,
    "",
    `export const LEGACY_ROW_CODES = Object.freeze(${renderValue(rowCodes(), 0)});`,
    "",
    `export const UNIVERSAL_ROW_EXTRA_KEYS = Object.freeze(${renderValue(universalExtraKeys(), 0)});`,
    "",
    "/** 行码 → 槽位/缺省/参数域。 */",
    "export const PRIMITIVES = Object.freeze({",
    primitiveRows,
    "});",
    "",
    "/** SceneBake 已实现、但产品行格式尚未开放的 prop 清单（G3 待接入）。 */",
    "export const PENDING_PROPS = Object.freeze([",
    pendingRows,
    "]);",
    "",
    "/** 几何门禁 / 法线算子共享阈值（真源 SceneFramework QUALITY_GATE，勿手改）。 */",
    `export const QUALITY_GATE_MIRROR = Object.freeze(${renderValue({
      hardEdgeDegrees: QUALITY_GATE.hardEdgeDegrees,
      hardEdgeToleranceDeg: QUALITY_GATE.hardEdgeToleranceDeg,
      uvStretchRatio: QUALITY_GATE.uvStretchRatio,
      weldEpsilon: QUALITY_GATE.weldEpsilon,
      uvSeamEpsilon: QUALITY_GATE.uvSeamEpsilon,
    }, 0)});`,
    "",
  ].join("\n");
}
/**
 * 紧凑零件行（c/w/p/t/l/e/x/s/f/n/r/q/h/g/z）的 schema 投影：槽位缺省 + 尾槽 extra 可编码字典。
 *
 * 真源已收拢到 `src/ir/contract/rowContracts.ts`（RowContract）：本文件只做投影，
 * 以原有导出名/类型暴露，写端（archetypeRuntime.toRow / triOf / resolveBevel）、反推读端
 * （archetypeBounds.decodeRow / archetypeInfer）、烘焙读端（SceneBake compact.decodePart）
 * 与 Mudules 纯 JS 镜像（decl-prop/src/contract/primitives.generated.mjs）都从这里/真源取值，
 * 禁止在各自文件里再写数字字面量。
 *
 * 口径分两层，不要混：
 *   - `ROW_KIND_SCHEMA` = **紧凑行层**缺省（行里省略该槽时，读写双方共同假定什么值）；
 *   - SceneBake `content/props/*.ts` 的 PropParamSchema = **builder 参数层**缺省
 *     （params 对象里省略该键时，几何构建器假定什么值）。参数层缺省只影响
 *     「直接按 params 调 builder」的通道；紧凑行通道的 params 由本表显式填满。
 *
 * 尾槽 extra 字典（P1-1）：行尾的普通对象不再白名单 3 键，而是由 `ROW_EXTRA_SCHEMA[行码]`
 * 驱动——每一项声明 `key`（行内键）/ `field`（PartSpec 字段）/ `param`（SceneBake builder 参数名）。
 * 写入端 toRow 按表产出、反推层 infer 按表还原、烘焙端 compact.decodePart 按表回填 params。
 * `{}` 占位语义保持：有尾槽字典但无旋转时，旋转位仍写 `0` 占位，字典永远落在最后一位。
 *
 * 纯 JS 镜像 `Mudules/decl-prop/src/contract/primitives.mjs` 的数据段已改为由
 * `renderMudulesPrimitiveMirror()` 生成（`primitives.generated.mjs`），由
 * `SceneBake.Tests/contract-drift.test.ts` 与 `Mudules/tools/contract/row-schema.test.mjs` 双端对拍。
 */

import {
  ROW_CONTRACTS,
  ROW_UNIVERSAL_EXTRA,
  projectRowExtraSchema,
  projectRowKindSchema,
  rowCodes,
  type RowContract,
  type RowExtraContract,
  type RowKind,
} from "../ir/contract/index.js";

export type { RowKind };

/** 尾槽 extra 字典的一项：行内键 / PartSpec 字段 / SceneBake builder 参数名。 */
export type RowExtraField = RowExtraContract;

/** 行层缺省表（由 RowContract.defaults 投影，深冻结）。 */
export const ROW_KIND_SCHEMA = projectRowKindSchema();

/** 行码 → 尾槽 extra 字典（由 RowContract.extras 投影；空数组 = 无专属尾槽字典，仍接受 UNIVERSAL_EXTRA）。 */
export const ROW_EXTRA_SCHEMA: Readonly<{ readonly [K in RowKind]: readonly RowExtraField[] }> = projectRowExtraSchema();

/** 与行码无关的通用尾槽（P1-2 通用算子栈 `ops`）：所有行码都接受，排在行码专属键之后。 */
export const UNIVERSAL_EXTRA: readonly RowExtraField[] = ROW_UNIVERSAL_EXTRA;

/** 全行码尾槽 extra 键并集（去重保序；含通用键；向后兼容旧导出）。 */
export const ROW_EXTRA_KEYS: readonly string[] = Object.freeze(
  [...new Set([...Object.values(ROW_EXTRA_SCHEMA).flatMap((fields) => fields.map((field) => field.key)), ...UNIVERSAL_EXTRA.map((field) => field.key)])],
);

/** 取某行码的 extra 字典表（行码专属键在前 + 通用键在后）；未知行码仍返回通用键表。 */
export function rowExtraFields(kind: string): readonly RowExtraField[] {
  const own = (ROW_EXTRA_SCHEMA as Record<string, readonly RowExtraField[] | undefined>)[kind] ?? [];
  return own.length > 0 ? [...own, ...UNIVERSAL_EXTRA] : UNIVERSAL_EXTRA;
}

/** 取某行码某 extra 键的声明；未登记返回 undefined。 */
export function rowExtraField(kind: string, key: string): RowExtraField | undefined {
  return rowExtraFields(kind).find((field) => field.key === key);
}

/** 已开放行码（由契约键序导出；供工具做遍历，替代各自硬编码列表）。 */
export const ROW_CODES: readonly string[] = rowCodes();

/** 取某行码的完整契约（槽位/缺省/尾槽/元信息）；未知行码返回 undefined。 */
export function rowContract(code: string): RowContract | undefined {
  return (ROW_CONTRACTS as Record<string, RowContract | undefined>)[code];
}
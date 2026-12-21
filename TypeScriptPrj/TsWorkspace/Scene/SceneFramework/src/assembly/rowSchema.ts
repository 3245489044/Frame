/**
 * 紧凑零件行（c/w/p/t/l/e/x/s）的 schema 真源：槽位缺省 + 尾槽 extra 可编码字典。
 *
 * 为什么单列一份：写端（archetypeRuntime.toRow / triOf / resolveBevel）、反推读端
 * （archetypeBounds.decodeRow / archetypeInfer）、烘焙读端（SceneBake compact.decodePart）
 * 历史上各自硬编码缺省，已经漂移成三套（p 14/16/20、l 20,1 / 20,2 / 28,2 …）。
 * 现在三方都从本文件取值，禁止在各自文件里再写数字字面量。
 *
 * 口径分两层，不要混：
 *   - 本文件 = **紧凑行层**缺省（行里省略该槽时，读写双方共同假定什么值）；
 *   - SceneBake `content/props/*.ts` 的 PropParamSchema = **builder 参数层**缺省
 *     （params 对象里省略该键时，几何构建器假定什么值）。参数层缺省只影响
 *     「直接按 params 调 builder」的通道；紧凑行通道的 params 由本表显式填满。
 *
 * 尾槽 extra 字典（P1-1）：行尾的普通对象不再白名单 3 键，而是由本文件的
 * `ROW_EXTRA_SCHEMA[行码]` 驱动——每一项声明 `key`（行内键）/ `field`（PartSpec 字段）/
 * `param`（SceneBake builder 参数名）。写端 toRow 按表产出、反推层 infer 按表还原、
 * 烘焙端 compact.decodePart 按表回填 params。`{}` 占位语义保持：有尾槽字典但无旋转时，
 * 旋转位仍写 `0` 占位，字典永远落在最后一位。
 *
 * 纯 JS 工具区镜像：Mudules `decl-prop/src/contract/primitives.mjs` 的 slots[].default
 * 与 defaults 必须与本表逐键相等，由 `Mudules/tools/contract/row-schema.test.mjs` 对拍；
 * `ROW_EXTRA_SCHEMA` 与 SceneBake builder PropParamSchema 的对拍同在该测试。
 */

export const ROW_KIND_SCHEMA = Object.freeze({
  /** 盒：bevel 0.012（墙 w 为 0.008），圆角段数 bs 缺省 2（不写进 extra 以省字节）。 */
  c: Object.freeze({ bevel: 0.012, bevelSegments: 2 }),
  w: Object.freeze({ bevel: 0.008, bevelSegments: 2 }),
  /** 柱：seg 缺省 14，端部圆角 fil 缺省 0。 */
  p: Object.freeze({ segments: 14, fillet: 0 }),
  /** 管：seg 缺省 14，第 6 槽是**端部圆角 fillet**（不是壁厚）；builder 的 pipe.fillet 消费它。 */
  t: Object.freeze({ segments: 14, fillet: 0 }),
  /** 旋成体：seg 20 / 母线细分 refine 1 / 壳厚 thickness 0。 */
  l: Object.freeze({ segments: 20, refine: 1, thickness: 0 }),
  /** 椭球：经线 seg 14 / 纬线 rings 8。 */
  e: Object.freeze({ segments: 14, rings: 8 }),
  /** 轮廓挤出：depth 0.1 / bevel 0。 */
  x: Object.freeze({ depth: 0.1, bevel: 0 }),
  /** 扫掠：截面 sides 16 / 脊线细分 refine 2 / 壳厚 thickness 0。 */
  s: Object.freeze({ sides: 16, refine: 2, thickness: 0 }),
  /** 地坪 f：与墙 w 同槽位，圆角缺省 0.02（floor builder 口径），bs 缺省 2。 */
  f: Object.freeze({ bevel: 0.02, bevelSegments: 2 }),
  /** 参数板 n：方位向 sides 32 / 布厚 thickness 0.008。 */
  n: Object.freeze({ sides: 32, thickness: 0.008 }),
  /** 垂条 r：12 个数值槽缺省与 strandAlong builder 完全一致。 */
  r: Object.freeze({
    count: 3,
    length: 0.4,
    spread: 0.1,
    depth: 0.02,
    width: 0.06,
    widthEnd: 0.04,
    thickness: 0.006,
    bend: 0,
    waveCycles: 0,
    waveAmplitude: 0,
    sides: 6,
    stations: 8,
  }),
  /** 环带拓扑 q / 面片布局 h：壳厚缺省 0（单层）。 */
  q: Object.freeze({ thickness: 0 }),
  h: Object.freeze({ thickness: 0 }),
  /** 参数域网格 g：u/v 向格数 24 / 壳厚 0。 */
  g: Object.freeze({ nu: 24, nv: 24, thickness: 0 }),
  /** 多实体放样 z：折痕角 50° / 接触 AO 强度 0.45。 */
  z: Object.freeze({ crease: 50, ao: Object.freeze({ strength: 0.45 }) }),
});

export type RowKind = keyof typeof ROW_KIND_SCHEMA;

/** 尾槽 extra 字典的一项：行内键 / PartSpec 字段 / SceneBake builder 参数名。 */
export interface RowExtraField {
  readonly key: string;
  readonly field: string;
  readonly param: string;
  /** 顶层标量数字是否按 r4 量化（写入端口径；物体/布尔/字符串不量化）。 */
  readonly numeric?: boolean;
}

const BEVEL_EXTRA: readonly RowExtraField[] = Object.freeze([
  { key: "bs", field: "bs", param: "bevelSegments", numeric: true },
  { key: "bl", field: "bl", param: "bulge", numeric: true },
  { key: "w", field: "warp", param: "warp" },
]);

const LATHE_EXTRA: readonly RowExtraField[] = Object.freeze([
  { key: "adaptive", field: "adaptive", param: "adaptive" },
  { key: "stationBudget", field: "stationBudget", param: "stationBudget", numeric: true },
  { key: "arcStartDeg", field: "arcStartDeg", param: "arcStartDeg", numeric: true },
  { key: "arcLengthDeg", field: "arcLengthDeg", param: "arcLengthDeg", numeric: true },
  { key: "arcStartEndDeg", field: "arcStartEndDeg", param: "arcStartEndDeg", numeric: true },
  { key: "arcLengthEndDeg", field: "arcLengthEndDeg", param: "arcLengthEndDeg", numeric: true },
  { key: "pleats", field: "pleats", param: "pleats" },
  { key: "ringSpacing", field: "ringSpacing", param: "ringSpacing" },
  { key: "w", field: "warp", param: "warp" },
  { key: "ripple", field: "ripple", param: "ripple" },
  { key: "plates", field: "plates", param: "plates" },
]);

const ELLIPSOID_EXTRA: readonly RowExtraField[] = Object.freeze([
  { key: "w", field: "warp", param: "warp" },
]);

const SWEEP_EXTRA: readonly RowExtraField[] = Object.freeze([
  // 壳厚走专用槽（第 7 槽 thick），不重复进字典；这里只放其余 builder 可消费参数。
  { key: "capStart", field: "capStart", param: "capStart" },
  { key: "capEnd", field: "capEnd", param: "capEnd" },
  { key: "ripple", field: "ripple", param: "ripple" },
  { key: "plates", field: "plates", param: "plates" },
  { key: "widthAxis", field: "widthAxis", param: "widthAxis" },
  { key: "section", field: "section", param: "section" },
  { key: "ringSpacing", field: "ringSpacing", param: "ringSpacing" },
  { key: "clampToSpine", field: "clampToSpine", param: "clampToSpine" },
  { key: "adaptive", field: "adaptive", param: "adaptive" },
  { key: "w", field: "warp", param: "warp" },
  { key: "relief", field: "relief", param: "relief" },
  { key: "openings", field: "openings", param: "openings" },
]);

const PANEL_EXTRA: readonly RowExtraField[] = Object.freeze([
  { key: "pleats", field: "pleats", param: "pleats" },
  { key: "hem", field: "hem", param: "hem" },
  // PartSpec.outline 已被挤出 x 占用（[x,y][]）；参数板自由轮廓落 panelOutline。
  { key: "outline", field: "panelOutline", param: "outline" },
  { key: "ringSpacing", field: "ringSpacing", param: "ringSpacing" },
  { key: "wrinkle", field: "wrinkle", param: "wrinkle" },
]);

const WARP_ONLY_EXTRA: readonly RowExtraField[] = Object.freeze([
  { key: "w", field: "warp", param: "warp" },
]);

const PARAM_GRID_EXTRA: readonly RowExtraField[] = Object.freeze([
  // PartSpec 用 gridField 承接，避免与 builder 参数 field 同名歧义。
  { key: "f", field: "gridField", param: "field" },
  { key: "w", field: "warp", param: "warp" },
]);

const NONE_EXTRA: readonly RowExtraField[] = Object.freeze([]);

/** 行码 → 尾槽 extra 字典（顺序即写入端键序；空数组 = 该行码无尾槽字典）。 */
export const ROW_EXTRA_SCHEMA = Object.freeze({
  c: BEVEL_EXTRA,
  w: BEVEL_EXTRA,
  p: NONE_EXTRA,
  t: NONE_EXTRA,
  l: LATHE_EXTRA,
  e: ELLIPSOID_EXTRA,
  x: NONE_EXTRA,
  s: SWEEP_EXTRA,
  f: BEVEL_EXTRA,
  n: PANEL_EXTRA,
  r: NONE_EXTRA,
  q: WARP_ONLY_EXTRA,
  h: WARP_ONLY_EXTRA,
  g: PARAM_GRID_EXTRA,
  z: NONE_EXTRA,
} satisfies Record<RowKind, readonly RowExtraField[]>);

/** 全行码尾槽 extra 键并集（去重保序；向后兼容旧导出）。 */
export const ROW_EXTRA_KEYS: readonly string[] = Object.freeze(
  [...new Set(Object.values(ROW_EXTRA_SCHEMA).flatMap((fields) => fields.map((field) => field.key)))],
);

/** 取某行码的 extra 字典表；未知行码返回空表。 */
export function rowExtraFields(kind: string): readonly RowExtraField[] {
  return (ROW_EXTRA_SCHEMA as Record<string, readonly RowExtraField[] | undefined>)[kind] ?? [];
}

/** 取某行码某 extra 键的声明；未登记返回 undefined。 */
export function rowExtraField(kind: string, key: string): RowExtraField | undefined {
  return rowExtraFields(kind).find((field) => field.key === key);
}
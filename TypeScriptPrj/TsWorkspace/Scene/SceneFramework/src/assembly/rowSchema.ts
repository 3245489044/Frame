/**
 * 紧凑零件行（c/w/p/t/l/e/x/s）的 schema 真源：槽位缺省 + 尾槽 extra 可编码键。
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
 * 纯 JS 工具区镜像：Mudules `decl-prop/src/contract/primitives.mjs` 的 slots[].default
 * 与 defaults 必须与本表逐键相等，由 `Mudules/tools/contract/row-schema.test.mjs` 对拍。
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
});

export type RowKind = keyof typeof ROW_KIND_SCHEMA;

/** 盒类行尾槽 extra 字典允许编码的键（写端 toRow 产、读端 decodePart 认）。 */
export const ROW_EXTRA_KEYS = Object.freeze(["bs", "bl", "w"] as const);
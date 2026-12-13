/**
 * 地形场中立形状（MapVizKit 契约）。
 *
 * 与产品侧 `TerrainField` 字段对齐：行主序高度场 + 可达性掩码。视图层只读本形状，
 * 不直接依赖产品 `TerrainData`；产品类型到本形状的翻译由探针适配层完成。
 */

/** 地形高度场：行主序，第 j 行第 i 列下标 = `j * nx + i`。 */
export interface TerrainField {
  /** 单格世界尺寸（米）。 */
  readonly cell: number;
  /** 场地西界 x（米）。 */
  readonly x0: number;
  /** 场地北界 z（米）。 */
  readonly z0: number;
  /** 横向格数。 */
  readonly nx: number;
  /** 纵向格数。 */
  readonly nz: number;
  /** 行主序高度采样；缺数据时为空数组，不给占位假值。 */
  readonly heights: readonly number[];
  /** 可达性掩码：1 = 可站立基面；缺省为不提供掩码。 */
  readonly mask?: readonly number[];
}

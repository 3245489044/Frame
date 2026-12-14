/**
 * 自动排布共享契约：保留区、占地盒、座位、成组状态。
 * 纯类型层，无运行时依赖；由 root `autoplace.ts` 桶再暴露为公开 API。
 */

/** 锚点保留区（出生点、撤离信标、搜刮/刷怪点）；物件不得落入这些圆内。 */
export interface AutoKeepOut {
  readonly x: number;
  readonly z: number;
  readonly radius: number;
}

/** 角点口径占地盒：`{ minX, minZ, maxX, maxZ }`。 */
export interface Box {
  minX: number;
  minZ: number;
  maxX: number;
  maxZ: number;
}

export interface PlacedBox extends Box {
  readonly assetId: string;
  /** 非实体（可穿过）的物件不参与通路判定。 */
  readonly solid: boolean;
}

export interface Seat {
  x: number;
  z: number;
  yaw: number;
  ex: number;
  ez: number;
  jitter: number;
}

export interface GroupState {
  readonly axis: "x" | "z";
  /** line 类：垂直于排列轴的那条中心线坐标；cluster 类无用。 */
  readonly offset: number;
  readonly x: number;
  readonly z: number;
  count: number;
  /** 簇主题（首个落位资产的主题标签）：同簇后续配件优先同主题，形成成套组合。 */
  theme?: string;
}

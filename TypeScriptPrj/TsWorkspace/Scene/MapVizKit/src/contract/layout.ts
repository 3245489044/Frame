/**
 * 俯视布局子集（MapVizKit 中立契约）。
 *
 * 视图层只认这份最小形状，不直接依赖产品 `LayoutPlan` 全量契约；产品类型到本子集的
 * 翻译由探针适配层完成。纯数据、可序列化、可做哈希，不含 THREE / DOM / fs。
 */

/** 世界坐标矩形（米，平面）。 */
export interface TopdownRect {
  readonly min: { readonly x: number; readonly z: number };
  readonly max: { readonly x: number; readonly z: number };
}

/** 俯视房间：矩形平面范围 + 中心 + 语义角色。 */
export interface TopdownRoom {
  readonly id: string;
  /** 语义角色：entry / main / branch / exit。 */
  readonly role: string;
  readonly rect: TopdownRect;
  readonly center: { readonly x: number; readonly z: number };
  /** 空间视图类别（room / yard / street）；缺省为 room。 */
  readonly kind?: string;
}

/** 俯视墙段：按轴 / 固定坐标 / 区间 + 厚度 / 高度。 */
export interface TopdownWall {
  /** 墙线方向：x 沿 x 延伸，z 沿 z 延伸。 */
  readonly axis: 'x' | 'z';
  /** 墙线固定坐标（米）：axis=x 时为 z，axis=z 时为 x。 */
  readonly coord: number;
  /** 开口沿墙线的世界区间（米）。 */
  readonly from: number;
  readonly to: number;
  readonly thickness: number;
  readonly height: number;
}

/** 俯视道具：落位 / 朝向 / 占地 / 类别。 */
export interface TopdownProp {
  readonly position: { readonly x: number; readonly z: number };
  readonly kind: string;
  /** 占地尺寸（米，已按朝向旋转）：[沿 x, 沿 z]；缺省按点绘。 */
  readonly footprint?: readonly [number, number];
}

/** 俯视锚点：落位 / 类别 / 所属房间。 */
export interface TopdownAnchor {
  readonly position: { readonly x: number; readonly z: number };
  readonly kind: string;
  readonly roomId: string;
}

/** 场地大门：朝向 + 中心 + 宽度。 */
export interface TopdownGate {
  readonly side: string;
  readonly center: { readonly x: number; readonly z: number };
  readonly width: number;
}

/** 俯视场地：可玩范围边界 + 大门。 */
export interface TopdownZone {
  readonly bounds: TopdownRect;
  readonly gates: readonly TopdownGate[];
}

/** 俯视布局子集：房间 / 墙 / 道具 / 锚点 / 场地。 */
export interface TopdownLayout {
  readonly rooms: readonly TopdownRoom[];
  readonly walls: readonly TopdownWall[];
  readonly props: readonly TopdownProp[];
  readonly anchors: readonly TopdownAnchor[];
  readonly zone?: TopdownZone;
}

/**
 * 装配器端口契约（通用）：把产品阈值表 / 件级预算门禁 / 包络角色白名单从装配内核里剥出来。
 *
 * 装配内核只认端口函数与数值阈值；具体数值与角色词表由调用方注入（产品侧薄适配表）。
 */

/** 装配补齐 / 挂点登记所需的数值阈值（全部为米或无量纲比例）。 */
export interface AssemblerThresholds {
  /** 落地竖向实体件判定高度下限（米）：低于此值的薄平地不占地面散点位。 */
  readonly standingPartMin: number;
  /** 地面散点挂点栅格步距（米）。 */
  readonly groundAnchorSpacing: number;
  /** 地面挂点随机偏移幅度（× 步距）。 */
  readonly groundJitterRatio: number;
  /** 地面挂点避让半径（米）。 */
  readonly groundAvoidRadius: number;
  /** 可挂墙皮件的件高下限（米）。 */
  readonly wallAnchorMinHeight: number;
  /** 可挂墙皮件的面宽下限（米）。 */
  readonly wallAnchorMinWidth: number;
  /** 墙皮挂点的墙高比例。 */
  readonly wallAnchorYRatio: number;
  /** 墙皮挂点的离墙高度上限（米）。 */
  readonly wallAnchorYCap: number;
  /** 墙皮挂点离墙外表面的偏移（米）。 */
  readonly wallAnchorOffset: number;
  /** 余件占位半径系数（× 件最大边）。 */
  readonly surplusRadiusRatio: number;
  /** 余件占位间距系数（× 占位半径）。 */
  readonly surplusSpacingRatio: number;
  /** 余件占位间距下限（米）。 */
  readonly surplusSpacingFloor: number;
}

/** 装配器端口注入包。 */
export interface AssemblerPorts {
  readonly thresholds: AssemblerThresholds;
  /**
   * 单件三角成本门禁：返回超出上限时的上限值，未超限返回 null。
   * `role` 为件所属角色词（结构件与细节件可用不同上限）。
   */
  readonly partOverTriangleBudget: (role: string | undefined, triangles: number) => number | null;
  /** 包络判定：该角色（及附着方式）是否按半占地收进地块包络。 */
  readonly isEnvelopePart: (role: string, attach?: string) => boolean;
}
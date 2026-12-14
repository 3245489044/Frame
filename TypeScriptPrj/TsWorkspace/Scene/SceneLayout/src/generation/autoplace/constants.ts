/**
 * 自动排布几何 / 抽样常量：跨 `seats / score / zones / autolayout` 共享的阈值、半径与抽样预算。
 *
 * 纪律：这里只收拢**标量口径**，不调整几何判定与随机序列；评分权重系数随 P2 策略表一并迁移。
 * 单位：米 / 次 / 倍率，已在各常量注释标明。
 */

/** 门轴朝向判定与门带重叠的容差（米）。 */
export const DOOR_ZONE_EPS = 0.05;

/** 锚点保留半径（米）：入口/撤离信标；其余搜刮/刷怪点。 */
export const ANCHOR_RADIUS_ENTRY_EXIT = 3.2;
export const ANCHOR_RADIUS_OTHER = 1.5;

/** 楼梯井禁区圆相对井矩形半对角的外扩量（米）。 */
export const STAIR_WELL_RADIUS_PAD = 0.5;

/** 大门锚点缺省外偏进深（米）：`siteDepth` 未配置时兜底。 */
export const GATE_ANCHOR_DEFAULT_DEPTH = 4;

/** 簇扩散半径缺省值（米）：资产未声明 `cluster.spread` 时兜底。 */
export const CLUSTER_SPREAD_DEFAULT = 3.2;

/** 靠墙贴近判定阈值（米）：座位盒边到墙边小于该值视为贴墙。 */
export const WALL_NEAR_THRESHOLD = 0.6;

/** 邻近距离封顶（米）：超过该值按封顶计，避免远端距离压垮评分。 */
export const NEAR_DISTANCE_CAP = 4;

/** 散点候选席位数：实体掩体 / 可穿行装饰分别的抽样预算（非几何量）。 */
export const SCATTER_SEATS_SOLID = 10;
export const SCATTER_SEATS_DECOR = 40;

/** 簇内随机落位抽样次数。 */
export const CLUSTER_SAMPLE_ATTEMPTS = 8;

/** 座位位置抖动幅度（米）：沿墙 / 成排抽样时的 ± 扰动。 */
export const SEAT_JITTER = 0.3;

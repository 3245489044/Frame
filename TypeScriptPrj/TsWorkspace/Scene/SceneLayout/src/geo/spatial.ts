/**
 * 空间度量：布局里所有“净距 / 通道 / 守卫”都从少数物理量推导，而不是各写一个常数。
 *
 * 基础量只有四个：
 * - `agentRadius`：导航代理（玩家/怪物）的碰撞半径；
 * - `doorWidthMin`：布局里最窄的门洞宽度；
 * - `comfort`：双人错身时额外留的舒适余量，默认 `0.3 × agentRadius`；
 * - `guardCandidates`：每个槽位最多试几个座位，纯搜索预算，不是几何量。
 *
 * 派生量都有明确含义：
 * - `personalSpace = 2r`：单人站立的净空；
 * - `passingGap = 4r + c`：两人错身的最小通道；
 * - `itemGap = r/3`：实体件之间的反穿插余量；
 * - `decorGap = r/16`：可穿行小件之间只防共面闪烁；
 * - `seatJitter = r/2`：候选座位抖动不超过半个身位；
 * - `doorBufferSide = r + c/2`：门洞两侧的转身位；
 * - `doorBufferDepth = max(passingGap, d) + 2c`：门内先留出整段门宽，再加舒适余量；
 * - `spineWidth = max(passingGap, d)`：门到房心的主脊至少和门一样宽；
 * - `guardWallInset = r`：守卫栅格离墙的内收；
 * - `guardCell = passingGap/4`：守卫栅格约为通道的 1/4；
 * - `guardRadius = passingGap/2 - guardCell/√2`：膨胀半径的保守上限，
 *   保证任意对齐下通道中心仍有一列栅格存活；
 * - `doorPortalDepth = doorBufferSide + personalSpace + c/2`：门洞到主脊起点的距离。
 *
 * 换成更小的代理（例如宠物/小型敌人）时只需改 `agentRadius`，所有净距与守卫
 * 会一起收敛，不会出现“门宽改了但守卫栅格还是旧值”这类失配。
 */

export interface SpatialPolicy {
  /** 导航代理半径（米）。 */
  agentRadius: number;
  /** 双人错身的舒适余量（米），缺省 `0.3 × agentRadius`。 */
  comfort?: number;
  /** 覆盖最窄门宽（米）；缺省由调用方按实际门宽传入。 */
  doorWidthMin?: number;
  /** 每个槽位最多尝试几个座位；搜索预算，不是几何量。 */
  guardCandidates?: number;
}

export interface SpatialMetrics {
  readonly agentRadius: number;
  readonly personalSpace: number;
  readonly passingGap: number;
  readonly itemGap: number;
  readonly decorGap: number;
  readonly seatJitter: number;
  readonly doorBufferSide: number;
  readonly doorBufferDepth: number;
  readonly doorPortalDepth: number;
  readonly spineWidth: number;
  readonly guardWallInset: number;
  readonly guardCell: number;
  readonly guardRadius: number;
  readonly guardCandidates: number;
}

/** 与 `raidAudit` 默认的玩家碰撞半径一致。 */
export const DEFAULT_AGENT_RADIUS = 0.35;

export function deriveSpatialMetrics(
  policy: Partial<SpatialPolicy> = {},
  doorWidthMin = 0,
): SpatialMetrics {
  const agentRadius = policy.agentRadius ?? DEFAULT_AGENT_RADIUS;
  const comfort = policy.comfort ?? agentRadius * 0.3;
  const door = policy.doorWidthMin ?? doorWidthMin;
  const personalSpace = 2 * agentRadius;
  const passingGap = 4 * agentRadius + comfort;
  const guardCell = passingGap / 4;
  const doorBufferSide = agentRadius + comfort / 2;
  return {
    agentRadius,
    personalSpace,
    passingGap,
    itemGap: agentRadius / 3,
    decorGap: agentRadius / 16,
    seatJitter: agentRadius / 2,
    doorBufferSide,
    doorBufferDepth: Math.max(passingGap, door) + 2 * comfort,
    doorPortalDepth: doorBufferSide + personalSpace + comfort / 2,
    spineWidth: Math.max(passingGap, door),
    guardWallInset: agentRadius,
    guardCell,
    guardRadius: Math.max(0, passingGap / 2 - guardCell / Math.SQRT2),
    guardCandidates: policy.guardCandidates ?? 4,
  };
}

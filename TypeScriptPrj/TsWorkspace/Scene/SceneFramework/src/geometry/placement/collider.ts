/**
 * 共线区间合并与局部偏移换算（碰撞聚合通用原语）。
 *
 * 把一组带厚度、按同一轴测坐标（墙线 / 轨道 / 围栏线）排布的区间，按给定间隙阈值
 * 合并为连续段（run），并丢弃短于最小段长的碎段；再把世界位移换算到宿主的局部 x/z。
 * 纯函数：不读件册、不碰角色，输入输出都是标量。
 */

export interface CollinearSegment<TIndex = number> {
  readonly lo: number;
  readonly hi: number;
  readonly index: TIndex;
  readonly thickness: number;
}

export interface CollinearRun<TIndex = number> {
  readonly lo: number;
  readonly hi: number;
  readonly thickness: number;
  readonly segments: readonly CollinearSegment<TIndex>[];
}

export interface CollinearMergeOptions {
  /** 相邻区间间隙不超过该值即合并（默认 0.03）。 */
  readonly mergeGap?: number;
  /** 合并后短于该长度的段丢弃（默认 0.3）。 */
  readonly minRun?: number;
}

/** 同一轴测坐标上的区间合并：先排序，再吃间隙，最后按最小段长过筛。 */
export function mergeCollinearRuns<TIndex>(
  segments: readonly CollinearSegment<TIndex>[],
  options: CollinearMergeOptions = {},
): CollinearRun<TIndex>[] {
  const mergeGap = options.mergeGap ?? 0.03;
  const minRun = options.minRun ?? 0.3;
  const sorted = segments.filter((segment) => segment.hi > segment.lo).slice().sort((a, b) => a.lo - b.lo);
  const rawRuns: CollinearSegment<TIndex>[][] = [];
  let current: CollinearSegment<TIndex>[] = [];
  let hi = -Infinity;
  for (const segment of sorted) {
    if (current.length > 0 && segment.lo - hi <= mergeGap) {
      current.push(segment);
      hi = Math.max(hi, segment.hi);
    } else {
      if (current.length > 0) rawRuns.push(current);
      current = [segment];
      hi = segment.hi;
    }
  }
  if (current.length > 0) rawRuns.push(current);

  return rawRuns
    .map((run) => {
      const lo = Math.min(...run.map((segment) => segment.lo));
      const hiEnd = Math.max(...run.map((segment) => segment.hi));
      const thickness = Math.max(...run.map((segment) => segment.thickness));
      return { lo, hi: hiEnd, thickness, segments: run };
    })
    .filter((run) => run.hi - run.lo >= minRun);
}

export interface LocalOffset {
  readonly x: number;
  readonly z: number;
}

/** 世界位移 (dxWorld, dzWorld) 绕 yaw 旋到宿主局部 x/z（与换轴约定一致）。 */
export function localOffsetOf(dxWorld: number, dzWorld: number, yaw: number): LocalOffset {
  const cos = Math.cos(yaw);
  const sin = Math.sin(yaw);
  return {
    x: dxWorld * cos - dzWorld * sin,
    z: dxWorld * sin + dzWorld * cos,
  };
}

/** 碰撞状态判定输入：由调用方按件角色 / 是否实体 / 是否聚合 / 是否降级给出布尔事实。 */
export interface ColliderDispositionInput {
  readonly allowSolid: boolean;
  readonly isDressing: boolean;
  readonly demoted: boolean;
  readonly hasAggregatedSolid: boolean;
  readonly partSolid: boolean;
  readonly covered: boolean;
  readonly structural: boolean;
}

/** 碰撞状态判定结果：结构语义与物理盒解耦（结构件 solid 永远为真，盒注册由其余标志决定）。 */
export interface ColliderDisposition {
  readonly collides: boolean;
  readonly mergedCollider: boolean;
  readonly colliderSuppressed: boolean;
  readonly solid: boolean;
  readonly hadBox: boolean;
  readonly colliderDemoted: boolean;
}

/**
 * 碰撞状态判定真值表（通用规则）：
 * - 装饰件 / 被预算降级的件不注册盒；
 * - 聚合盒覆盖的件记 mergedCollider，自身不再单独注册；
 * - 结构件 `solid` 恒为真，未注册盒时记 colliderSuppressed；
 * - 原本应有盒但最终不碰撞的件记 colliderDemoted。
 */
export function resolveColliderDisposition(input: ColliderDispositionInput): ColliderDisposition {
  const collides =
    input.allowSolid &&
    !input.isDressing &&
    !input.demoted &&
    (input.hasAggregatedSolid ? true : input.partSolid && !input.covered);
  const mergedCollider = input.covered && !input.isDressing && !input.demoted;
  const colliderSuppressed = input.structural && !collides && !mergedCollider;
  const solid = input.structural ? true : collides || mergedCollider;
  const hadBox = input.hasAggregatedSolid || (input.partSolid && !input.covered);
  const colliderDemoted = hadBox && !collides;
  return { collides, mergedCollider, colliderSuppressed, solid, hadBox, colliderDemoted };
}

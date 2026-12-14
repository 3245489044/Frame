/**
 * 自动布置的同款上限：单房上限 + 全图上限。
 *
 * 纯函数：只按资产槽位 class 与房间数折算上限，不碰几何、不消费随机。
 */

/**
 * 单房同款上限：装饰件靠数量铺底，但不该出现「一房 30 个同样的油壶」。
 * 触顶后该件退出本房候选，抽件自然轮到同槽位的其它模型。
 */
const PER_ROOM_USE_CAPS: Readonly<Record<string, number>> = {
  "cover.mass": 5,
  "cover.low": 6,
  "prop.tall": 4,
  "prop.decor": 10,
};

export function useCapOf(className: string): number {
  return PER_ROOM_USE_CAPS[className] ?? 8;
}

/**
 * 全图同款上限：单房上限只能挡住"一间屋里堆同款"，跨房仍可累积。
 * 按"每间房允许该 class 出现几件"折算成全图上限，超出即排除，
 * 抽件滑向同槽位的其它模型，不让一件模型霸榜整张图。
 */
const PER_ROOM_GLOBAL_QUOTA: Readonly<Record<string, number>> = {
  "cover.mass": 1,
  "cover.low": 1.2,
  "prop.tall": 1.2,
  "prop.decor": 1.5,
};

export function globalCapOf(className: string, roomCount: number): number {
  const quota = PER_ROOM_GLOBAL_QUOTA[className] ?? 2.5;
  // 至少留 4 件：房间很少时上限别把该 class 直接掐死，牺牲多样性换可见密度不值得。
  return Math.max(4, Math.round(Math.max(1, roomCount) * quota));
}

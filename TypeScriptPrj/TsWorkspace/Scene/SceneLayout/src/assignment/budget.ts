/**
 * 碰撞预算守卫：按总账把装配件从「低价值」到「高价值」逐件摘掉碰撞盒。
 *
 * 为什么要在装配完之后单独算：装配期只能看到已经落位的那批件，后续还有环带、配套件、
 * 散件会继续往上叠碰撞盒，"只看剩余额度"天然算不准。唯一可靠的做法是等全图件齐了，
 * 再按总账逐件降级。
 *
 * 降级而不是删除：删一件墙板会在围挡上留一个缺块，比"能穿过去"更刺眼。
 * 所以只摘 `collider` 字段、保留几何，并在 `params` 上留 `colliderDemoted` 供诊断。
 *
 * 纯计划变换：不碰 THREE、不读文件，输入输出都是 `LayoutPlan`。
 */

import type { LayoutPlan, LayoutProp } from "../plan.js";

export interface ColliderBudgetOptions {
  /** 只降级 `params.source` 等于该值的件；缺省 `building`（装配产物的约定来源标记）。 */
  readonly source?: string;
  /**
   * 角色 → 降级权重：数值越小越先摘。缺省 `deck/structure = 1`、`wall = 2`、`volume = 3`。
   * 未登记的角色权重为 0，不参与降级。
   */
  readonly roleWeights?: Readonly<Record<string, number>>;
  /** 允许把体积件（容器/房体本体）也降级。只有在次要件不够、预算又被吃穿时才开。 */
  readonly allowVolume?: boolean;
  /**
   * 把内容件（非建筑部件）也纳入降级候选。内容件永远排在建筑件之前：
   * 先摘纯装饰/低掩体，再摘环带箱体，最后才动建筑墙体——保住"建筑能挡人"这条底线。
   */
  readonly includeContent?: boolean;
  /** 内容件用途 → 降级权重（越小越先摘）；缺省见 `CONTENT_WEIGHTS`。 */
  readonly contentWeights?: Readonly<Record<string, number>>;
}

export interface ColliderBudgetResult {
  readonly plan: LayoutPlan;
  /** 处理后的碰撞盒总数（含墙与门）。 */
  readonly colliders: number;
  /** 被摘掉碰撞盒的件数。 */
  readonly demoted: number;
}

const DEFAULT_WEIGHTS: Readonly<Record<string, number>> = { deck: 1, structure: 1, wall: 2, volume: 3 };
/** 内容件按用途分档：纯装饰 → 低掩体 → 掩体主体/营地 → 环带箱体。 */
const CONTENT_WEIGHTS: Readonly<Record<string, number>> = {
  'prop.decor': 0,
  'cover.low': 1,
  'cover.mass': 2,
  'yard.camp': 2,
  'yard.container': 3,
};
/** 建筑件整体排在内容件之后：内容权重最大 3，建筑从 10 起。 */
const BUILDING_WEIGHT_OFFSET = 10;

/** 计划里的碰撞盒总数：带 collider 的 prop + 墙 + 门。 */
export function countColliders(plan: LayoutPlan): number {
  return plan.props.filter((prop) => prop.collider).length + plan.walls.length + plan.doors.length;
}

export function enforceColliderBudget(
  plan: LayoutPlan,
  budget: number,
  options: ColliderBudgetOptions = {},
): ColliderBudgetResult {
  const total = countColliders(plan);
  if (total <= budget) return { plan, colliders: total, demoted: 0 };

  const source = options.source ?? "building";
  const weights = options.roleWeights ?? DEFAULT_WEIGHTS;
  const contentWeights = options.contentWeights ?? CONTENT_WEIGHTS;
  const includeContent = options.includeContent === true;
  const maxWeight = options.allowVolume ? 3 : 2;
  const roleWeightOf = (prop: LayoutProp): number =>
    weights[String(prop.params?.buildingRole ?? "")] ?? 0;
  const weightOf = (prop: LayoutProp): number =>
    prop.params?.source === "building"
      ? BUILDING_WEIGHT_OFFSET + roleWeightOf(prop)
      : contentWeights[String(prop.params?.usage ?? "")] ?? 1.5;

  const candidates = plan.props
    .map((prop, index) => ({ prop, index }))
    .filter(({ prop }) => Boolean(prop.collider))
    .filter(({ prop }) => {
      if (!includeContent) {
        if (prop.params?.source !== source) return false;
        const weight = roleWeightOf(prop);
        return weight >= 1 && weight <= maxWeight;
      }
      if (prop.params?.source === "building") {
        const weight = roleWeightOf(prop);
        return weight >= 1 && weight <= maxWeight;
      }
      return true;
    })
    .sort((a, b) => weightOf(a.prop) - weightOf(b.prop));

  const need = total - budget;
  const victims = new Set(candidates.slice(0, need).map(({ index }) => index));
  if (victims.size === 0) return { plan, colliders: total, demoted: 0 };

  const props = plan.props.map((prop, index) => {
    if (!victims.has(index)) return prop;
    const { collider: _drop, ...rest } = prop;
    return {
      ...rest,
      params: { ...prop.params, solid: false, colliderDemoted: true },
    } as LayoutProp;
  });
  const next: LayoutPlan = { ...plan, props };
  return { plan: next, colliders: countColliders(next), demoted: victims.size };
}

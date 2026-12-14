/**
 * 房间级候选池缓存。
 *
 * 为什么需要：自动排布是**拒绝采样**——一个槽位放不下就排除一件再抽，
 * 单间实测平均每个物件要抽 190 次（`bench` 侧统计：19 万次抽取 / 1000 件）。
 * 每次抽取都重新按 角色/材质/排除/主题分级 过滤整个类别池（平均 450 条），
 * 于是 8700 万次无谓遍历——这就是布局段 9 秒的大头。
 *
 * 角色、材质、主题分级在同一间房里是常量，只有"排除集"和"同款衰减"在变。
 * 前四者建槽位时算一次；衰减由 `notePlaced` 改一个叶子；排除集临时置零再恢复。
 * 抽样结果与 `pickAssetFromPool` 同口径（同样的候选顺序、权重与 RNG 消耗）。
 */

import type { LayoutRole } from "../../config.js";
import type { SlotRole } from "../archetype.js";
import {
  castAgainstPurpose,
  purposeCastWeight,
  type NormalizedPurpose,
  type PurposeCast,
} from "../purpose.js";
import { gradeOf, type ThemeSpec } from "../theme.js";
import { EMPTY_USES, type AssetPoolCache, type AssetPoolSlot, type NormalizedAssetSpec } from "./types.js";
import { createWeightIndex, poolFromGroup, weightOf } from "./weight.js";

export function createAssetPoolCache(
  groups: ReadonlyMap<string, readonly NormalizedAssetSpec[]>,
  role: LayoutRole,
  themeContext: { primary: ThemeSpec; companions: readonly string[] } | null,
  /** 房间用途身份；提供后按 primary/companion/accent/forbidden 分层加权。缺省不启用。 */
  purpose?: NormalizedPurpose | null,
): AssetPoolCache {
  const slots = new Map<string, AssetPoolSlot>();
  const all: AssetPoolSlot[] = [];
  // 实体/装饰属性按「全目录」建档：槽位是懒建的，只靠 `slot()` 填表会漏掉
  // "先在某类别落位、后面才建另一个类别槽位"的资产，导致衰减口径不一致。
  const solids = new Map<string, boolean>();
  for (const bucket of groups.values()) {
    for (const asset of bucket) solids.set(asset.id, asset.solid);
  }
  /** 本房各件已落位次数：槽位表是懒建的，后建的表必须继承已有的同款衰减。 */
  const usesById = new Map<string, number>();
  // 槽位角色 → 用途层级的权重偏置：主角位优先同域主角，配套位把同域降一档、配套族升一档，
  // 点缀位优先跨域 accent；未声明 slotRole 时偏置恒为 1（零漂移）。
  const ROLE_CAST_BIAS: Readonly<Record<SlotRole, Record<PurposeCast, number>>> = {
    primary: { primary: 1.35, companion: 0.9, accent: 0.7, forbidden: 1 },
    companion: { primary: 0.72, companion: 1.6, accent: 0.85, forbidden: 1 },
    accent: { primary: 0.8, companion: 0.9, accent: 1.25, forbidden: 1 },
  };
  // 建槽位时的基准权重：uses 全 0，即「角色基准 × 主题倍率 × 用途分层倍率」。
  const purposeMult = (asset: NormalizedAssetSpec, slotRole?: SlotRole): number => {
    const cast = purpose ? castAgainstPurpose(asset, purpose) : null;
    if (!cast) return 1;
    const base = purposeCastWeight(cast);
    const bias = slotRole ? ROLE_CAST_BIAS[slotRole][cast] : 1;
    return base * bias;
  };
  const themeMult = themeContext ? weightOf({ role, uses: EMPTY_USES, themeContext }) : null;
  const baseWithoutTheme = weightOf({ role, uses: EMPTY_USES });
  const baseWeightFor = (asset: NormalizedAssetSpec, slotRole?: SlotRole): number => {
    const base = baseWithoutTheme(asset);
    return base * (themeMult ? themeMult(asset) : 1) * purposeMult(asset, slotRole);
  };
  /** 同款衰减系数（实体强去重、装饰中等去重）。 */
  const factorOf = (assetId: string): number => {
    const uses = usesById.get(assetId) ?? 0;
    const solid = solids.get(assetId) ?? true;
    return 1 / (solid ? 1 + uses : 1 + uses * 0.5);
  };

  return {
    slot(className, material, theme, castRole) {
      const key = `${className}::${material ?? 'any'}::${themeContext ? 'ctx' : (theme ?? '')}::${castRole ?? ''}`;
      const cached = slots.get(key);
      if (cached) return cached;
      const base = poolFromGroup(groups, { className, material }).filter(
        (asset) =>
          (!asset.roles || asset.roles.includes(role)) &&
          (material === undefined || (material === 'decor' ? !asset.solid : asset.solid)),
      );
      let themed: readonly NormalizedAssetSpec[];
      if (themeContext) {
        themed = base.filter((asset) => {
          if (!asset.theme) return false;
          const grade = gradeOf(asset.theme, themeContext.primary, themeContext.companions);
          return grade === "primary" || grade === "companion";
        });
      } else if (theme) {
        themed = base.filter((asset) => asset.tags.includes(theme));
      } else {
        themed = [];
      }
      for (const asset of base) solids.set(asset.id, asset.solid);
      const slotWeight = (asset: NormalizedAssetSpec): number =>
        baseWeightFor(asset, castRole) * factorOf(asset.id);
      const slot: AssetPoolSlot = {
        base,
        themed,
        tables: {
          base: createWeightIndex(base, slotWeight),
          // 旧标签主题池要求命中两件以上才信主题信号，不足两件的池子等价于不存在。
          themed: themed.length >= (themeContext ? 1 : 2) ? createWeightIndex(themed, slotWeight) : null,
        },
      };
      slots.set(key, slot);
      all.push(slot);
      return slot;
    },

    pick(slot, request) {
      // 分级上下文：主池非空即用主池；旧标签：命中两件以上才信主题信号。
      const themedTable = slot.tables.themed;
      if (themedTable) {
        const themed = themedTable.pick(request.rng, request.exclude);
        if (themed) return themed;
      }
      return slot.tables.base.pick(request.rng, request.exclude);
    },

    notePlaced(assetId, uses) {
      usesById.set(assetId, uses);
      if (!solids.has(assetId)) return;
      const factor = factorOf(assetId);
      for (const slot of all) {
        slot.tables.base.scaleWeight(assetId, factor);
        slot.tables.themed?.scaleWeight(assetId, factor);
      }
    },
  };
}

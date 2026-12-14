/**
 * 自动布置的主题选择：取资产主题标签、按主题权重 × 角色亲和抽本房主主题。
 *
 * 纯函数：只消费规格表与随机流，不碰几何、不改入参。
 */

import type { Rng } from "scene-framework";

import type { NormalizedAssetSpec } from "../../assignment/assets.js";
import type { LayoutRoom } from "../../plan.js";
import type { ThemeSpec } from "../../assignment/theme.js";

/** 主题标签取资产 tags 的第一段（domain，如 logistics / military / municipal）。 */
export function themeOf(asset: NormalizedAssetSpec): string | undefined {
  const tag = asset.tags?.[0];
  return tag && tag.length > 0 ? tag : undefined;
}

/** 按主题权重 × 角色亲和抽本房主主题；权重全 0 时均匀取。 */
export function pickThemeSpec(
  specs: readonly ThemeSpec[],
  role: LayoutRoom["role"],
  rng: Rng,
): ThemeSpec {
  const scored = specs.map((spec) => ({
    spec,
    score: Math.max(0, spec.weight ?? 1) * (spec.roleAffinity?.[role] ?? 1),
  }));
  const total = scored.reduce((sum, entry) => sum + entry.score, 0);
  if (total <= 0) return specs[rng.int(0, specs.length - 1)];
  let cursor = rng.next() * total;
  for (const entry of scored) {
    cursor -= entry.score;
    if (cursor <= 0) return entry.spec;
  }
  return scored[scored.length - 1].spec;
}

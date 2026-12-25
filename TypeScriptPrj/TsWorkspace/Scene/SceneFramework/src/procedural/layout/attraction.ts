/**
 * 语义聚拢点（`AttractionSite`）：把"聚拢"写成声明锚点的势函数叠加，而非硬编码坐标。
 *
 *   势(p) = Σ_i weight_i · K_falloff( dist(p, geom_i) / radius_i )
 *   硬核(p) = ∃ i : hardCore_i > 0 且 dist(p, geom_i) < hardCore_i
 *
 * `dist` 对 anchor / patch 取到中心（`at`）的欧氏距离；对 axis 取到线段 `a-b` 的距离；
 * 对 trail 取到折线 `poly` 的最小距离（不足两点时退回 `at`）。
 */

import type { AttractionFalloff, AttractionSample, AttractionSite, FieldValues, SpatialField, Vec2 } from "./types.js";

function distPoint(a: Vec2, b: Vec2): number {
  return Math.hypot(a.x - b.x, a.z - b.z);
}

/** 点到线段距离。 */
export function distToSegment(p: Vec2, a: Vec2, b: Vec2): number {
  const abx = b.x - a.x;
  const abz = b.z - a.z;
  const lenSq = abx * abx + abz * abz;
  if (lenSq <= 1e-12) return distPoint(p, a);
  const t = Math.min(1, Math.max(0, ((p.x - a.x) * abx + (p.z - a.z) * abz) / lenSq));
  return Math.hypot(p.x - (a.x + abx * t), p.z - (a.z + abz * t));
}

/** 聚拢点到某点的几何距离。 */
export function attractionDistance(site: AttractionSite, p: Vec2): number {
  const { geom } = site;
  if (site.kind === "trail" && geom.poly && geom.poly.length >= 2) {
    let best = Number.POSITIVE_INFINITY;
    for (let i = 0; i + 1 < geom.poly.length; i += 1) {
      const d = distToSegment(p, geom.poly[i]!, geom.poly[i + 1]!);
      if (d < best) best = d;
    }
    return best;
  }
  if (site.kind === "axis" && geom.a && geom.b) return distToSegment(p, geom.a, geom.b);
  const at = geom.at ?? geom.a ?? geom.poly?.[0];
  if (!at) return Number.POSITIVE_INFINITY;
  return distPoint(p, at);
}

/** 衰减核：输入归一距离 `d ∈ [0, ∞)`，返回非负权重。 */
export function attractionKernel(falloff: AttractionFalloff, d: number): number {
  if (!(d >= 0)) return 0;
  switch (falloff) {
    case "gauss":
      return Math.exp(-0.5 * d * d);
    case "invSq":
      return 1 / (1 + d * d);
    case "linear":
      return d < 1 ? 1 - d : 0;
    default: {
      const never: never = falloff;
      throw new Error(`未知衰减核：${String(never)}`);
    }
  }
}

/** 一组聚拢点在 `p` 处的势（可加）与硬核判定。 */
export function potentialAt(sites: readonly AttractionSite[], p: Vec2): AttractionSample {
  let soft = 0;
  let hard = false;
  for (const site of sites) {
    const weight = Number.isFinite(site.weight) && site.weight > 0 ? site.weight : 0;
    const hardCore = site.hardCore !== undefined && Number.isFinite(site.hardCore) && site.hardCore > 0 ? site.hardCore : 0;
    if (weight === 0 && hardCore === 0) continue;
    const d = attractionDistance(site, p);
    if (!Number.isFinite(d)) continue;
    if (hardCore > 0 && d < hardCore) hard = true;
    if (weight === 0) continue;
    const radius = site.radius > 0 ? site.radius : (site.geom.radius ?? 1);
    soft += weight * attractionKernel(site.falloff, d / (radius > 0 ? radius : 1));
  }
  return { soft, hard };
}

/** 聚拢点场：通道 `attraction`（soft 势）与 `attractionHard`（1 = 落在硬核内）。 */
export function attractionField(sites: readonly AttractionSite[]): SpatialField<void> {
  return {
    channels: ["attraction", "attractionHard"],
    sample(p: Vec2): FieldValues {
      const sample = potentialAt(sites, p);
      return { attraction: sample.soft, attractionHard: sample.hard ? 1 : 0 };
    },
  };
}

/** 声明期校验：非法聚拢点（空 id / 负权重 / 非正半径 / 缺几何）逐条报告（fail-closed）。 */
export function validateAttractionSites(sites: readonly AttractionSite[]): string[] {
  const issues: string[] = [];
  const seen = new Set<string>();
  for (const site of sites) {
    if (!site.id) issues.push("聚拢点缺少 id");
    else if (seen.has(site.id)) issues.push(`聚拢点 id 重复：${site.id}`);
    else seen.add(site.id);
    if (!(Number.isFinite(site.weight) && site.weight >= 0)) issues.push(`聚拢点权重非法：${site.id}`);
    if (!(Number.isFinite(site.radius) && site.radius > 0) && !(site.geom.radius !== undefined && site.geom.radius > 0)) {
      issues.push(`聚拢点缺少正半径：${site.id}`);
    }
    if (site.hardCore !== undefined && !(Number.isFinite(site.hardCore) && site.hardCore >= 0)) {
      issues.push(`聚拢点硬核非法：${site.id}`);
    }
    if (site.kind === "axis" && !(site.geom.a && site.geom.b)) issues.push(`axis 聚拢点缺少 a/b：${site.id}`);
    if (site.kind === "trail" && !(site.geom.poly && site.geom.poly.length >= 2)) issues.push(`trail 聚拢点缺少折线：${site.id}`);
    if (site.kind !== "axis" && site.kind !== "trail" && !site.geom.at) issues.push(`聚拢点缺少中心 at：${site.id}`);
  }
  return issues;
}
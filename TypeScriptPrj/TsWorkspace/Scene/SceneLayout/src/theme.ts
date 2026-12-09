/**
 * 主题机制（分级）：把"房间主题"从选件过滤器升级为贯穿选型/成组的绑定维度。
 *
 * 两层分级：
 * -  taxonomy 分级：一级域 `domain`（军械/仓储/码头/建材/市政…）→ 二级族 `sub`（具体标签族）；
 * -  房内分级：一件资产相对本房主主题分为 `primary`（同域）/ `companion`（配套族）/ `accent`（跨域点缀）。
 *
 * 本模块只做纯解析与分级权重，不碰几何、不碰落位；缺省无 catalog 时调用方退回旧行为。
 */

import type { NormalizedAssetSpec } from "./assets.js";

/** 房内主题分级：主主题 / 配套族 / 跨域点缀。 */
export type ThemeGrade = "primary" | "companion" | "accent";

/** 资产解析出的主题绑定：归到哪个域、哪个二级族。 */
export interface ThemeBinding {
  readonly domain: string;
  readonly sub: string;
}

/** 主题规格：一个一级域及其下属二级族、配套族、角色亲和、骨架偏好。 */
export interface ThemeSpec {
  /** 一级域 id（主题主键）。 */
  readonly id: string;
  /** 展示名（日志/诊断用）。 */
  readonly label: string;
  /** 下属二级族标签集合。 */
  readonly subs: readonly string[];
  /** 抽中权重；缺省 1。 */
  readonly weight?: number;
  /** 入池最小资产数；缺省沿用 THEME_MIN_ASSETS。 */
  readonly minAssets?: number;
  /** 角色亲和：缺省 1，越高越适配该房间角色。 */
  readonly roleAffinity?: Readonly<Record<string, number>>;
  /** 偏好骨架 id；缺省不限。 */
  readonly archetypes?: readonly string[];
  /** 配套二级族（同域内允许共现的族）。 */
  readonly companions?: readonly string[];
  /** 材质/做旧倾向标签，交给变体与 aging 层。 */
  readonly tone?: string;
}

/** 主题目录：标签 → 二级族映射 + 域规格表（产品侧提供，框架只消费）。 */
export interface ThemeCatalog {
  readonly map: Readonly<Record<string, string>>;
  readonly specs: readonly ThemeSpec[];
}

/** 主题入池最小资产数（与旧 THEME_MIN_ASSETS 口径一致）。 */
export const THEME_MIN_ASSETS = 8;

/** 分级权重梯度：主主题优先，配套次之，跨域点缀降权但不为 0。 */
export const THEME_WEIGHT: Readonly<Record<ThemeGrade, number>> = {
  primary: 3,
  companion: 1.6,
  accent: 0.6,
};

/** 按二级族找到所属域规格；找不到返回 undefined。 */
export function specForSub(catalog: ThemeCatalog, sub: string): ThemeSpec | undefined {
  return catalog.specs.find((spec) => spec.subs.includes(sub));
}

/** 各域的父级占位族（域名本身或 `-core` 后缀）；其余子族为具体叶子族。 */
function coreSubs(catalog: ThemeCatalog): ReadonlySet<string> {
  const core = new Set<string>();
  for (const spec of catalog.specs) {
    const c = spec.subs.find((sub) => sub === spec.id || sub.endsWith("-core")) ?? spec.subs[0];
    core.add(c);
  }
  return core;
}

/**
 * 解析单条资产的主题绑定；标签都不在映射表上时返回 undefined。
 *
 * 目录标签顺序为 `[父, 父/叶, 叶]`：优先具体叶子族，父级占位族兜底；
 * 不依赖标签数组顺序猜主题。
 */
export function resolveAssetTheme(
  asset: { readonly tags?: readonly string[] },
  catalog: ThemeCatalog,
): ThemeBinding | undefined {
  const core = coreSubs(catalog);
  const subs: string[] = [];
  for (const tag of asset.tags ?? []) {
    const sub = catalog.map[tag];
    if (sub && !subs.includes(sub)) subs.push(sub);
  }
  if (subs.length === 0) return undefined;
  const chosen = subs.find((sub) => !core.has(sub)) ?? subs[0];
  const spec = specForSub(catalog, chosen);
  return spec ? { domain: spec.id, sub: chosen } : undefined;
}

/** 收集资产数达门槛的域规格；计数按一级域聚合。 */
export function collectThemeSpecs(
  assets: readonly Pick<NormalizedAssetSpec, "tags">[],
  catalog: ThemeCatalog,
  minAssets: number = THEME_MIN_ASSETS,
): ThemeSpec[] {
  const counts = new Map<string, number>();
  for (const asset of assets) {
    const binding = resolveAssetTheme(asset, catalog);
    if (!binding) continue;
    counts.set(binding.domain, (counts.get(binding.domain) ?? 0) + 1);
  }
  return catalog.specs.filter((spec) => (counts.get(spec.id) ?? 0) >= minAssets);
}

/** 配套二级族清单（缺省为空）。 */
export function companionsOf(spec: ThemeSpec): readonly string[] {
  return spec.companions ?? [];
}

/** 判定资产相对本房主主题的分级：同域配套族为 companion，其余同域为 primary，跨域为 accent。 */
export function gradeOf(
  binding: ThemeBinding,
  primary: ThemeSpec,
  companions: readonly string[],
): ThemeGrade {
  if (binding.domain !== primary.id) return "accent";
  return companions.includes(binding.sub) ? "companion" : "primary";
}

/** 分级对应的选件权重倍率。 */
export function themeWeightOf(grade: ThemeGrade): number {
  return THEME_WEIGHT[grade];
}

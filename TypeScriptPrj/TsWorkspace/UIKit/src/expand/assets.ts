/**
 * 图片资源表：`asset:<id>` → 真实 URL。
 *
 * 为什么要有这一层：`screens/*.json` 的夹具里，同一张物品图标会被 grid 与清单各绑一次，
 * 跨屏（bag / loot / stash）还会再存一遍；一个 64px 的 SVG 写成 data URI 后 4~5 KB，
 * 三个屏就是十几 KB 的纯重复。把图从"数据结构"里抽出来按 id 引用，
 * 屏文件只剩 `asset:icon:gold` 这种十几个字节的指针。
 *
 * 与组件（`components.ts`）的分工：组件展开是**结构**复用，资源表是**字节**复用。
 * 两者都在布局前解析，运行期与烘焙走同一份实现。
 */

import type { UiAssets, UiScreen } from '../spec/types.js';

export const ASSET_PREFIX = 'asset:';

/** 判断一个字符串是不是资源引用（而不是 data/http URL）。 */
export function isAssetRef(value: unknown): value is string {
  return typeof value === 'string' && value.startsWith(ASSET_PREFIX);
}

/**
 * 把 `asset:<id>` 换成资源表里的 URL；不是引用时原样返回。
 * 取不到时返回 `null`，让上层按"图片缺失"处理（门禁会报 `ui/unknown-asset`）。
 */
export function resolveAsset(value: unknown, assets?: UiAssets): unknown {
  if (!isAssetRef(value)) return value;
  const url = assets?.[value.slice(ASSET_PREFIX.length)];
  return url ?? null;
}

/** 合并资源表：后给的覆盖先给的；屏内的局部表优先于项目级共享表。 */
export function withAssets(screen: UiScreen, assets?: UiAssets): UiScreen {
  if (!assets || Object.keys(assets).length === 0) return screen;
  return { ...screen, assets: { ...assets, ...(screen.assets ?? {}) } };
}

/** 收集屏里所有资源引用的 id（结构、夹具、样式三处都扫），供校验与工具统计。 */
export function collectAssetRefs(screen: UiScreen): string[] {
  const found = new Set<string>();
  const walk = (value: unknown): void => {
    if (isAssetRef(value)) {
      found.add(value.slice(ASSET_PREFIX.length));
      return;
    }
    if (Array.isArray(value)) return value.forEach(walk);
    if (value === null || typeof value !== 'object') return;
    for (const entry of Object.values(value as Record<string, unknown>)) walk(entry);
  };
  walk(screen.root);
  walk(screen.fixtures);
  return [...found];
}
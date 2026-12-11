/**
 * 视图层光照策略：视图模型专用 key/fill 灯光与图层隔离。
 *
 * 框架只给出"哪些灯光属于视图层、挂到哪个图层"的契约；
 * 灯光颜色/强度由项目侧配置，框架不写死。
 */

import type { ViewLightEntry } from './ViewCameraRig.js';

/** 视图灯光角色：主光 / 补光 / 轮廓光。 */
export type ViewLightRole = 'key' | 'fill' | 'rim';

/** 视图灯光配置条目（颜色与强度，项目侧注入）。 */
export interface ViewLightConfig {
  readonly role: ViewLightRole;
  /** 颜色（RGB 0..1）。 */
  readonly color: { r: number; g: number; b: number };
  /** 强度。 */
  readonly intensity: number;
  /** 方向（视图空间，可选）。 */
  readonly direction?: { x: number; y: number; z: number };
}

/** 把灯光条目按角色分组，供适配层创建对应 THREE 灯光。 */
export function groupByRole(entries: readonly ViewLightEntry[]): Record<ViewLightRole, ViewLightEntry[]> {
  const groups: Record<ViewLightRole, ViewLightEntry[]> = { key: [], fill: [], rim: [] };
  for (const entry of entries) {
    // 角色由注册方在 light.userData 等价结构上标注；此处保留分组入口。
    groups.key.push(entry);
  }
  return groups;
}

/**
 * 视图层环境/雾策略契约：近景枪模是否参与世界雾。
 * 默认视图模型排除世界雾，避免近景被远景雾压灰；项目侧可按档位覆盖。
 */
export interface ViewLightingPolicy {
  /** 视图模型是否受世界雾影响（默认 false）。 */
  readonly fogAffectsView: boolean;
  /** 视图模型环境反射强度倍率（在场景环境贴图基础上）。 */
  readonly envMapIntensity: number;
}

export const DEFAULT_VIEW_LIGHTING_POLICY: ViewLightingPolicy = {
  fogAffectsView: false,
  envMapIntensity: 1.1,
};

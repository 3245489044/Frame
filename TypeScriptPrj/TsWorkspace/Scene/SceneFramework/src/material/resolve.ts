/**
 * 材质声明 → 解析结果（纯值层纯函数，零 THREE）。
 *
 * 把预设合并（presets）与规范化（normalize）串成一条只读流水；内核/工厂层消费
 * `ResolvedMaterialSpec`，不在自己手里重复填缺省、夹数值。
 */

import type { MaterialSpec } from './types.js';
import { resolveSpec, resolveEnvIntensity, type ResolvedMaterial, type SurfaceKind } from './presets.js';
import { normalizeMaterial, type NormalizedMaterial } from './normalize.js';

/** 解析结果：响应参数 + 规范化数值 + 环境反射强度。 */
export interface ResolvedMaterialSpec extends ResolvedMaterial, NormalizedMaterial {}

/** 解析一份材质声明：预设打底 → 覆写覆盖 → 数值夹取。 */
export function resolveMaterialSpec(spec: MaterialSpec, kind?: SurfaceKind): ResolvedMaterialSpec {
  const resolved = resolveSpec(spec, kind);
  const normalized = normalizeMaterial(spec);
  return {
    ...resolved,
    ...normalized,
  };
}

export { resolveEnvIntensity };

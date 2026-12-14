/**
 * 资产规范化与校验：把产品侧声明的 AssetSpec 收敛成排布引擎读的 NormalizedAssetSpec，
 * 并核对 id/kind/classes/stack/变体层数等可玩约束。纯函数，零随机。
 */

import { DiagnosticBag, type Diagnostic } from "scene-framework";

import { LayoutDiagnosticCode } from "../../diagnostics.js";
import { DEFAULT_CLEARANCE, MIN_SIZE, type AssetSpec, type NormalizedAssetSpec } from "./types.js";

export function normalizeAsset(spec: AssetSpec): NormalizedAssetSpec {
  const size = [Math.max(MIN_SIZE, spec.size[0]), Math.max(MIN_SIZE, spec.size[1])] as const;
  const stack = spec.stack
    ? { maxLayers: Math.max(1, Math.floor(spec.stack.maxLayers)), layerHeight: Math.max(0.01, spec.stack.layerHeight) }
    : undefined;
  return {
    id: spec.id,
    kind: spec.kind,
    ...(spec.name ? { name: spec.name } : {}),
    size: [size[0], size[1]],
    height: Math.max(0.01, spec.height ?? Math.max(size[0], size[1]) * 0.5),
    clearance: Math.max(0, spec.clearance ?? DEFAULT_CLEARANCE),
    classes: spec.classes,
    ...(spec.roles ? { roles: spec.roles } : {}),
    weight: Math.max(0.0001, spec.weight ?? 1),
    weightByRole: spec.weightByRole ?? {},
    rotatable: spec.rotatable ?? true,
    solid: spec.solid ?? true,
    ...(stack ? { stack } : {}),
    ...(spec.cluster ? { cluster: { max: Math.max(1, spec.cluster.max), spread: Math.max(0.2, spec.cluster.spread) } } : {}),
    coverageWeight: Math.max(0.01, spec.coverageWeight ?? 1),
    ...(spec.collider ? { collider: spec.collider } : {}),
    variants: (spec.variants ?? []).map((variant) => ({
      weight: Math.max(0.0001, variant.weight ?? 1),
      ...(variant.yaw !== undefined ? { yaw: variant.yaw } : {}),
      ...(variant.layers !== undefined ? { layers: Math.max(1, Math.floor(variant.layers)) } : {}),
      scale: Math.max(0.01, variant.scale ?? 1),
      params: variant.params ?? {},
    })),
    params: spec.params ?? {},
    tags: spec.tags ?? [],
    ...(spec.domain ? { domain: spec.domain } : {}),
    ...(spec.family ? { family: spec.family } : {}),
  };
}

export function normalizeAssets(specs: readonly AssetSpec[]): NormalizedAssetSpec[] {
  return specs.map(normalizeAsset);
}

export function validateAssets(specs: readonly NormalizedAssetSpec[]): Diagnostic[] {
  const bag = new DiagnosticBag();
  const ids = new Set<string>();

  if (specs.length === 0) {
    bag.warning(LayoutDiagnosticCode.ConfigAssetInvalid, "assets 为空，自动排布不会产出任何物件", { path: "assets" });
    return bag.toArray();
  }

  for (const spec of specs) {
    const path = `assets.${spec.id}`;
    if (!spec.id || ids.has(spec.id)) {
      bag.error(LayoutDiagnosticCode.ConfigAssetInvalid, `资产 id 为空或重复：${spec.id}`, { path });
      continue;
    }
    ids.add(spec.id);
    if (!spec.kind) bag.error(LayoutDiagnosticCode.ConfigAssetInvalid, `资产 ${spec.id} 缺少 kind`, { path });
    if (!(spec.size[0] >= MIN_SIZE) || !(spec.size[1] >= MIN_SIZE)) {
      bag.error(LayoutDiagnosticCode.ConfigAssetInvalid, `资产 ${spec.id} 的 size 必须 > 0`, { path });
    }
    if (spec.classes.length === 0) {
      bag.error(LayoutDiagnosticCode.ConfigAssetInvalid, `资产 ${spec.id} 没有声明 classes，永远不会被选中`, { path });
    }
    if (spec.stack && spec.stack.maxLayers < 1) {
      bag.error(LayoutDiagnosticCode.ConfigAssetInvalid, `资产 ${spec.id} 的 stack.maxLayers 必须 ≥ 1`, { path });
    }
    for (const variant of spec.variants) {
      if (variant.layers !== undefined && spec.stack && variant.layers > spec.stack.maxLayers) {
        bag.error(
          LayoutDiagnosticCode.ConfigAssetInvalid,
          `资产 ${spec.id} 的变体层数 ${variant.layers} 超过 stack.maxLayers ${spec.stack.maxLayers}`,
          { path },
        );
      }
    }
  }

  return bag.toArray();
}

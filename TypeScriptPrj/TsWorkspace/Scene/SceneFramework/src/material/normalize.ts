/**
 * 材质声明规范化：schema 校验、缺省填充、数值夹取（纯值层纯函数，零 THREE）。
 *
 * 边界：本层只做"把不完整的 spec 补成可消费的结果"，不构造材质、不挂补丁。
 * 校验失败返回错误描述数组，由内核层决定抛错还是回落素面；不在此静默吞掉。
 */

import { clamp } from '../math/num.js';
import type { MaterialSpec } from './types.js';
import { isValidAgingId } from './agingLexicon.js';
import { isValidDecalId } from './decalCatalog.js';

/** 数值夹取区间；超出区间在规范化时收敛到边界。 */
const RANGE = {
  opacity: { min: 0, max: 1 },
  emissiveIntensity: { min: 0, max: 10 },
  roughness: { min: 0, max: 1 },
  metalness: { min: 0, max: 1 },
  envMapIntensity: { min: 0, max: 2 },
} as const;

function normalizeOptionalNumber(
  value: number | undefined,
  min: number,
  max: number,
): number | undefined {
  return value === undefined ? undefined : clamp(value, min, max);
}

/** 规范化后的数值字段集合；undefined 表示未声明，由下游走各自缺省。 */
export interface NormalizedMaterial {
  readonly color: number | string | undefined;
  readonly roughness: number | undefined;
  readonly metalness: number | undefined;
  readonly envMapIntensity: number | undefined;
  readonly opacity: number | undefined;
  readonly emissiveIntensity: number | undefined;
}

/**
 * 规范化 spec：夹取响应数值，保留其余声明原样。
 * 不做颜色解包（解包需要 THREE.Color，留在内核层）。
 */
export function normalizeMaterial(spec: MaterialSpec): NormalizedMaterial {
  return {
    color: spec.color,
    roughness: normalizeOptionalNumber(spec.roughness, RANGE.roughness.min, RANGE.roughness.max),
    metalness: normalizeOptionalNumber(spec.metalness, RANGE.metalness.min, RANGE.metalness.max),
    envMapIntensity: normalizeOptionalNumber(
      spec.envMapIntensity,
      RANGE.envMapIntensity.min,
      RANGE.envMapIntensity.max,
    ),
    opacity: normalizeOptionalNumber(spec.opacity, RANGE.opacity.min, RANGE.opacity.max),
    emissiveIntensity: normalizeOptionalNumber(
      spec.emissiveIntensity,
      RANGE.emissiveIntensity.min,
      RANGE.emissiveIntensity.max,
    ),
  };
}

/**
 * 校验 spec 结构：返回问题描述数组；空数组 = 通过。
 * 只查可静态判定的结构性问题（必填通道、非法枚举、通道互斥），不审美术值。
 */
export function validateMaterial(spec: MaterialSpec): readonly string[] {
  const issues: string[] = [];

  if (spec.kind === 'fx') {
    if (!spec.fx?.program) issues.push("kind=fx 必须声明 fx.program");
  }
  if (spec.fx && spec.kind !== 'fx') {
    issues.push('fx 引用只在 kind=fx 下消费，其他类别忽略 fx 字段');
  }
  if (spec.pbr && spec.pbr.preset.length === 0) {
    issues.push('pbr.preset 为空串；素面回退应省略 pbr 字段');
  }
  if (spec.transparent === false && spec.opacity !== undefined && spec.opacity < 1) {
    issues.push('transparent=false 时声明了 opacity<1，透明度不生效');
  }
  for (const agingId of spec.aging ?? []) {
    if (!isValidAgingId(agingId)) issues.push(`非法做旧词汇 id: "${agingId}"（不在 agingLexicon 表内）`);
  }
  for (const decalId of spec.decals ?? []) {
    if (!isValidDecalId(decalId)) issues.push(`非法贴花槽位 id: "${decalId}"（不在 decalCatalog 表内）`);
  }
  return issues;
}

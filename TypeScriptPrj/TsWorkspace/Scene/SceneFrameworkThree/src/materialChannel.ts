/**
 * 材质通道策略注册表（Three.js 适配层）。
 *
 * 把"材质属于哪个通道、深度写不写、renderOrder 区间、是否参与雾/反射"
 * 从项目侧每个材质工厂收拢到这里。ViewmodelKit / ViewFxKit 与世界层共用同一套分类规则。
 *
 * 通道划分（与 ViewFxKit 对齐）：
 * - opaque：不透明，写深度；
 * - alphaTest：镂空裁剪，写深度；
 * - transparent：半透明叠加，不写深度，后提交。
 */

import type * as THREE from "three";

/** 材质通道。 */
export type MaterialChannel = "opaque" | "alphaTest" | "transparent";

/** 通道策略：深度/测试/裁剪/renderOrder/雾/反射。 */
export interface MaterialChannelPolicy {
  readonly channel: MaterialChannel;
  readonly depthWrite: boolean;
  readonly depthTest: boolean;
  readonly alphaTest: number;
  readonly renderOrder: number;
  readonly fog: boolean;
  readonly envMapIntensity: number;
}

/** 通道默认策略表。 */
export const CHANNEL_POLICIES: Record<MaterialChannel, MaterialChannelPolicy> = {
  opaque: {
    channel: "opaque",
    depthWrite: true,
    depthTest: true,
    alphaTest: 0,
    renderOrder: 10,
    fog: true,
    envMapIntensity: 1,
  },
  alphaTest: {
    channel: "alphaTest",
    depthWrite: true,
    depthTest: true,
    alphaTest: 0.3,
    renderOrder: 11,
    fog: true,
    envMapIntensity: 0.8,
  },
  transparent: {
    channel: "transparent",
    depthWrite: false,
    depthTest: true,
    alphaTest: 0,
    renderOrder: 20,
    fog: false,
    envMapIntensity: 0.6,
  },
};

/** 判定材质所属通道：透明叠加 / alphaTest / 不透明。 */
export function channelOf(material: THREE.Material): MaterialChannel {
  const std = material as THREE.MeshStandardMaterial;
  if (material.transparent && (std.alphaTest ?? 0) <= 0) return "transparent";
  if ((std.alphaTest ?? 0) > 0) return "alphaTest";
  return "opaque";
}

/** 单个材质的通道诊断条目。 */
export interface MaterialChannelEntry {
  /** 材质对象标识（调试用，不暴露内部 id 语义）。 */
  readonly name: string;
  /** 归属通道。 */
  readonly channel: MaterialChannel;
  /** 深度写开关。 */
  readonly depthWrite: boolean;
  /** renderOrder。 */
  readonly renderOrder: number;
  /** alphaTest 裁剪阈值。 */
  readonly alphaTest: number;
}

/** 视图层材质通道统计结果。 */
export interface MaterialChannelReport {
  /** 按通道分组的材质条目。 */
  readonly byChannel: Record<MaterialChannel, MaterialChannelEntry[]>;
  /** 各通道材质数量。 */
  readonly counts: Record<MaterialChannel, number>;
  /** 透明通道是否存在深度写（异常：透明材质一般不写深度）。 */
  readonly transparentDepthWrite: boolean;
}

/**
 * 材质通道诊断：遍历一组材质，按通道归类并统计深度写 / renderOrder / 裁剪。
 * 纯 Three.js 读取，不修改材质；供调试/门禁对照"视图层材质通道分布"。
 * @param materials 待统计的材质集合。
 */
export function reportMaterialChannels(
  materials: readonly THREE.Material[],
): MaterialChannelReport {
  const byChannel: Record<MaterialChannel, MaterialChannelEntry[]> = {
    opaque: [],
    alphaTest: [],
    transparent: [],
  };
  const counts: Record<MaterialChannel, number> = { opaque: 0, alphaTest: 0, transparent: 0 };

  for (const material of materials) {
    const std = material as THREE.MeshStandardMaterial;
    const order = (material as THREE.MeshStandardMaterial & { renderOrder?: number }).renderOrder ?? 0;
    const channel = channelOf(material);
    const entry: MaterialChannelEntry = {
      name: material.name,
      channel,
      depthWrite: material.depthWrite,
      renderOrder: order,
      alphaTest: std.alphaTest ?? 0,
    };
    byChannel[channel].push(entry);
    counts[channel] += 1;
  }

  const transparentDepthWrite = byChannel.transparent.some((entry) => entry.depthWrite);
  return { byChannel, counts, transparentDepthWrite };
}

/** 策略查询：按材质回推通道，返回对应策略。 */
export function policyFor(material: THREE.Material): MaterialChannelPolicy {
  return CHANNEL_POLICIES[channelOf(material)];
}

/**
 * 把通道策略应用到材质：透明标记、深度写/测试、alphaTest、雾、环境反射强度。
 * 不覆盖项目侧显式设置的 opacity；只收拢通道相关的渲染状态。
 */
export function applyChannelPolicy(
  material: THREE.Material,
  policy: MaterialChannelPolicy,
): THREE.Material {
  material.transparent = policy.channel === "transparent";
  material.depthWrite = policy.depthWrite;
  material.depthTest = policy.depthTest;

  const fogMaterial = material as FogMaterial;
  if (typeof fogMaterial.fog === "boolean") fogMaterial.fog = policy.fog;

  const std = material as THREE.MeshStandardMaterial;
  if (typeof std.alphaTest === "number") std.alphaTest = policy.alphaTest;
  if (typeof std.envMapIntensity === "number") std.envMapIntensity = policy.envMapIntensity;
  return material;
}

/** 带 fog 开关的材质最小结构（THREE.Material 上 fog 为可选属性）。 */
interface FogMaterial extends THREE.Material {
  fog?: boolean;
}

/**
 * 通道注册表：按业务 kind 登记策略，项目侧只选 kind，不再逐材质重复判断。
 * 与 ViewFxRegistry 职责对齐：这里是 Three.js 落地实现，ViewFxKit 是引擎无关契约。
 */
export class MaterialPolicyRegistry {
  private readonly byKind = new Map<string, MaterialChannelPolicy>();

  constructor(presets: Record<string, Partial<MaterialChannelPolicy>> = {}) {
    for (const [kind, preset] of Object.entries(presets)) {
      this.register(kind, preset);
    }
  }

  /** 登记/覆盖一种业务材质的通道策略。 */
  register(kind: string, preset: Partial<MaterialChannelPolicy>): void {
    const channel: MaterialChannel = preset.channel ?? "opaque";
    const base = CHANNEL_POLICIES[channel];
    this.byKind.set(kind, { ...base, ...preset, channel });
  }

  /** 查询某种业务材质的策略；未登记回落到不透明通道。 */
  policy(kind: string): MaterialChannelPolicy {
    return this.byKind.get(kind) ?? CHANNEL_POLICIES.opaque;
  }

  /** 把策略应用到材质并返回策略。 */
  apply(kind: string, material: THREE.Material): MaterialChannelPolicy {
    const policy = this.policy(kind);
    applyChannelPolicy(material, policy);
    return policy;
  }

  /** 已登记的业务材质种类。 */
  kinds(): readonly string[] {
    return [...this.byKind.keys()];
  }
}

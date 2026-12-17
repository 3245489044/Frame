/**
 * Uber 逐实例属性通道契约（纯值层，零 THREE、零 GLSL）。
 *
 * 口径：
 * - 单件外观差异（色调 / 细节参数 / 图集偏移缩放）下沉到几何逐实例 attribute，
 *   不再逐材质开 uniform / 闭包；材质缓存键只进声明层输入，实例差异不进键。
 * - 本模块只定义通道名、类型、语义与 spec 字段到通道的映射；具体 attribute 写入
 *   （BufferAttribute / InstancedBufferAttribute）由装配层完成，着色器安装由 Uber 适配器承担。
 *
 * 既有并存通道：`aSurf`（武器曲率磨损）、`aInnerColor/aRoughness/aRelief`（史莱姆胶体），
 * 不在本契约重定义。
 */

import type { MaterialSpec } from './types.js';

/** 细节档参数（中立子集）：与运行时 `SurfaceDetailOptions` 对齐，模型层不反向 import 渲染层，
 *  故在此镜像需要的分量。 */
export interface UberSurfaceDetail {
  readonly tileMeters: number;
  readonly macroMeters: number;
  readonly variation: number;
  readonly patch: number;
  readonly grime: number;
  readonly wet: number;
  readonly dust: number;
  readonly microNormal: number;
}

/** Uber 逐实例属性通道表：通道名 → 类型 / 语义。 */
export const UBER_ATTRIBUTE_CHANNELS = {
  /** 表面参数第一组：tile、macro、grime、wet（对应细节档 uSdTile/uSdMacro/uSdGrime/uSdWet）。 */
  surface: { name: 'aSurface', type: 'vec4', semantic: 'tile macro grime wet' } as const,
  /** 表面参数第二组：dust、var、detailLayer、roughnessScale（uSdDust/uSdVar/microNormal）。 */
  surface2: { name: 'aSurface2', type: 'vec4', semantic: 'dust var detailLayer roughnessScale' } as const,
  /** 每件色调（涂装 / LED / 自发光），替代逐件改材质 color/emissive。 */
  tint: { name: 'aTint', type: 'vec3', semantic: 'per-instance tint' } as const,
  /** 图集偏移 + 缩放（uv 偏移 xy、缩放 zw），替代逐材质 repeat/offset。 */
  uv: { name: 'aUv', type: 'vec4', semantic: 'uv offset uv scale' } as const,
} as const;

export type UberChannelKey = keyof typeof UBER_ATTRIBUTE_CHANNELS;

/** 一组逐实例属性值：通道名 → 定长元组（与上表类型对齐）。 */
export interface UberInstanceValues {
  readonly aSurface?: readonly [number, number, number, number];
  readonly aSurface2?: readonly [number, number, number, number];
  readonly aTint?: readonly [number, number, number];
  readonly aUv?: readonly [number, number, number, number];
}

/**
 * 细节档参数 → `aSurface / aSurface2` 两组逐实例分量的归一映射。
 *
 * 分量顺序固定，装配层按序写 attribute；缺省分量回落细节档默认值，不在此夹取数值。
 */
export function surfaceDetailToAttributes(
  detail: UberSurfaceDetail,
): Pick<UberInstanceValues, 'aSurface' | 'aSurface2'> {
  return {
    aSurface: [detail.tileMeters, detail.macroMeters, detail.grime, detail.wet],
    aSurface2: [detail.dust, detail.variation, detail.patch, detail.microNormal],
  };
}

/**
 * 判断 spec 是否需要走逐实例色调通道。
 *
 * 口径：声明了逐件可覆写的基色 / 自发光色时，由 `aTint` 承载，材质基色保持中性；
 * 未声明则不挂该通道。顶点色分层（vertexColors）由几何 `color` 属性承担，不在此列。
 */
export function tintChannelDeclared(spec: MaterialSpec): boolean {
  return spec.color !== undefined || spec.emissive !== undefined;
}

/**
 * 判断 spec 是否带图集 / UV 通道（逐实例 UV 偏移缩放）。
 *
 * 口径：声明了 PBR 贴图通道（pbr）时，图集页偏移由 `aUv` 承载；素面回退不挂。
 */
export function uvChannelDeclared(spec: MaterialSpec): boolean {
  return spec.pbr !== undefined;
}

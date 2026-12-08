/**
 * 内容层道具装配的共享设施：参数表类型、批次键、几何缓存与发射器。
 *
 * 纪律（沿用原 `bake/props.ts` 的口径）：
 * - 几何按 (kind, 参数) 缓存复用，批末统一释放；不允许每次 build 新建几何（批量会爆内存）。
 * - 未知参数不兜底：类型不符/越界直接抛，错误码稳定。
 * - 实例矩阵来自 object.matrix（ScenePlan 已反解），Props 不读声明、不重算坐标。
 * - 本模块不持有任何模块级可变状态：缓存与发射器都挂在 `createBuiltinProps()` 的实例里。
 */

import type * as THREE from "three";
import type { ScenePlanObject, SlotRule } from "scene-framework";
import type { BuildContext, PropBuilder } from "scene-framework-three";
import { readMaterialId, readWarp } from "../../bake/kindParams.js";
import { applyWarp } from "../../bake/warp.js";
import { contentHash } from "../../hash.js";

/**
 * 曲面修饰的唯一入口：几何定型（圆角/倒角/挤出）之后按参数里的 `warp` 沿轴变形。
 *
 * 纪律：这一层只动顶点、不动拓扑，所以任何 kind 都能挂；但必须在**定型之后**调用，
 * 否则圆角盒的半径会被缩放函数二次扭曲。位移后法线失效，统一重算（不重算会出现
 * 「每三角一档」的竖硬边，192px 预览里就是一片条纹）。
 */
export function deformByParams(
  geometry: THREE.BufferGeometry,
  params: Readonly<Record<string, unknown>>,
): THREE.BufferGeometry {
  const warp = readWarp(params);
  if (!warp) return geometry;
  const warped = applyWarp(geometry, warp);
  warped.computeVertexNormals();
  return warped;
}

/** 单个 kind 的参数表（供 kinds 动作与文档发现面使用）。 */
export interface PropParamSchema {
  readonly kind: string;
  readonly params: readonly { name: string; type: string; default: string; note: string }[];
}

/** 一个道具 = 一份 schema + 一个 builder；内容层每个道具模块导出这个结构。 */
export interface PropBuilderEntry {
  readonly schema: PropParamSchema;
  readonly builder: PropBuilder;
}

interface BatchKey {
  readonly batchId: string;
  readonly paramsKey: string;
  readonly materialId: string;
}

/**
 * 批次身份 = kind + 几何相关参数 + 材质 + 分槽规则；与实例顺序无关。
 *
 * 分槽规则是节点声明而非参数，但一个 `InstancedMesh` 只有一份几何/材质，
 * 槽位拆分是网格级属性：同一几何配不同分槽规则必须落不同批次。
 * 无槽位时不追加任何字段——历史配方的批次键与改前逐位一致。
 */
export function propBatchKey(
  kind: string,
  params: Readonly<Record<string, unknown>>,
  slots?: readonly SlotRule[],
): BatchKey {
  const geometryParams: Record<string, unknown> = {};
  for (const key of Object.keys(params)) {
    if (key === "material") continue;
    geometryParams[key] = params[key];
  }
  const slotsKey = slots && slots.length > 0 ? { slots } : {};
  const paramsKey = contentHash({ kind, params: geometryParams, ...slotsKey }).slice(0, 12);
  const materialId = readMaterialId(params);
  return { paramsKey, materialId, batchId: `${kind}|${paramsKey}|${materialId}` };
}

/** 几何缓存：同一份 (kind, 参数) 只创建一次，批末统一释放。 */
export class GeometryCache {
  private readonly map = new Map<string, THREE.BufferGeometry>();

  get(key: string, factory: () => THREE.BufferGeometry): THREE.BufferGeometry {
    const cached = this.map.get(key);
    if (cached) return cached;
    const geometry = factory();
    this.map.set(key, geometry);
    return geometry;
  }

  dispose(): void {
    for (const geometry of this.map.values()) geometry.dispose();
    this.map.clear();
  }
}

/**
 * 发射器：把「一个对象」落到批次 + 材质通道。
 *
 * `geometryFor` 只在缓存未命中时调用，且同批同参数的几何由缓存复用；
 * 材质从 `MaterialLibrary` 取，缺失直接抛（不造默认材质）。
 */
export type PropEmit = (
  ctx: BuildContext,
  kind: string,
  params: Readonly<Record<string, unknown>>,
  object: ScenePlanObject,
  geometryFor: (paramsKey: string) => THREE.BufferGeometry,
) => void;

export function createPropEmitter(cache: GeometryCache): PropEmit {
  return (ctx, kind, params, object, geometryFor) => {
    const key = propBatchKey(kind, params, object.slots);
    const material = ctx.materials.require(key.materialId);
    const geometry = cache.get(`${kind}|${key.paramsKey}`, () => geometryFor(key.paramsKey));
    ctx.batches.ensure(key.batchId, { geometry, material, castShadow: true, receiveShadow: true });
    ctx.batches.add(key.batchId, object.matrix);
  };
}

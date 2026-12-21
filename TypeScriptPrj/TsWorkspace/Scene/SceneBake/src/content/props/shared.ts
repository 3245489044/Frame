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
import { readMaterialId, readWarp } from "../../bake/params/readers/index.js";
import { applyModifierDecls, lowerEmitModifiers } from "../../bake/modifiers/stack.js";
import { applyWarp } from "../../bake/post/warp.js";
import { contentHash } from "../../hash.js";
import type { Vec3Tuple } from "../../recipe/schema.js";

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
    // 镜像标记参与批次键（它不是 material），所以翻面版与原件是两个几何，各自缓存。
    const geometry = cache.get(`${kind}|${key.paramsKey}`, () =>
      // 统一修改器栈（P0-2）：生成器产出基面后，显式 modifiers → ops.subdiv → mirror 走同一注册表。
      applyModifierDecls(geometryFor(key.paramsKey), lowerEmitModifiers(params), { kind }),
    );
    ctx.batches.ensure(key.batchId, { geometry, material, castShadow: true, receiveShadow: true });
    ctx.batches.add(key.batchId, object.matrix);
  };
}

/**
 * 分桶发射器：一个节点套 N 个材质桶（如枪的 ano/steel/poly/glove）。
 *
 * 与单桶发射器的差别只有两处：
 * - batchId 多一段 bucketId，桶与桶不能共用一个 batch（几何/材质都不同）；
 * - 几何缓存键同样多一段 bucketId，同一组参数配不同桶是两个几何。
 * 实例矩阵是**同一份**：分桶只是把一个对象拆成几次 draw，不改变它摆在哪。
 */
export interface EmitBucket {
  readonly id: string;
  readonly material: string;
}

export interface EmitGroup {
  readonly buckets: readonly EmitBucket[];
  /** 惰性构桶：只有缓存未命中时才真正建几何，全命中时一次都不调。 */
  geometries(): ReadonlyMap<string, THREE.BufferGeometry>;
  /**
   * `ops` 是否已在几何构造期**逐零件**施加完（solidSet，P2-0b）：是则发射器不再对合并后的桶几何
   * 二次施加 `applyOps`（否则节点级 subdiv 会在贴合叠放的多壳合并网格上炸非流形）。
   */
  readonly opsApplied?: boolean;
}

export type PropEmitGroup = (
  ctx: BuildContext,
  kind: string,
  params: Readonly<Record<string, unknown>>,
  object: ScenePlanObject,
  group: EmitGroup,
) => void;

export function createPropEmitterGroup(cache: GeometryCache): PropEmitGroup {
  return (ctx, kind, params, object, group) => {
    const key = propBatchKey(kind, params, object.slots);
    for (const bucket of group.buckets) {
      const material = ctx.materials.require(bucket.material);
      const geometry = cache.get(`${kind}|${key.paramsKey}|${bucket.id}`, () => {
        const built = group.geometries().get(bucket.id);
        if (!built) throw new Error(`solidSet 桶 ${bucket.id} 没有几何`);
        // solidSet 在零件级已施加过 ops（`opsApplied`），这里不能再对合并几何施加一次；
        // 显式 modifiers / mirror 仍由同一修改器栈按规范序施加。
        return applyModifierDecls(
          built,
          lowerEmitModifiers(params, { opsApplied: group.opsApplied === true }),
          { kind },
        );
      });
      const batchId = `${kind}|${key.paramsKey}|${bucket.id}|${bucket.material}`;
      ctx.batches.ensure(batchId, { geometry, material, castShadow: true, receiveShadow: true });
      ctx.batches.add(batchId, object.matrix);
    }
  };
}

// ─── 程序化件描述器（compose 装配通道直构几何用）───────────────────────────
//
// PropBuilder 走 BuildContext 批次发射（常规 decl 链路）；描述器是同一份几何规格的
// 纯函数形态，compose 装配链路绕过批次，直接把产出的 BufferGeometry 桥接成 PartGlb。
// 两者同源：描述器产出几何，builder 只把它转发射进批次，不另写几何规格。

/** 描述器产出的单个网格：几何已平移到零件局部坐标（节点矩阵取单位阵）。 */
export interface PartMeshSpec {
  readonly geometry: THREE.BufferGeometry;
  /** 指向配方 materials 条目的材质 id。 */
  readonly materialId: string;
}

export interface PartColliderSpec {
  readonly min: Vec3Tuple;
  readonly max: Vec3Tuple;
}

export interface PartDescriptorResult {
  readonly name: string;
  readonly meshes: readonly PartMeshSpec[];
  readonly collider?: PartColliderSpec;
}

/** 一个程序化件的纯几何规格：不持 ctx、不读会话，参数未知/越界显式抛错。 */
export interface PartDescriptor {
  readonly kind: string;
  describe(params: Readonly<Record<string, unknown>>): PartDescriptorResult;
}

/** kind → 描述器注册表：与 PropRegistry 并存，compose 装配按 kind 取描述器。 */
export class PartDescriptorRegistry {
  private readonly descriptors = new Map<string, PartDescriptor>();

  register(descriptor: PartDescriptor): this {
    if (!descriptor.kind) throw new Error("PartDescriptor.kind 不能为空");
    if (this.descriptors.has(descriptor.kind)) {
      throw new Error(`PartDescriptor 重复注册: ${descriptor.kind}`);
    }
    this.descriptors.set(descriptor.kind, descriptor);
    return this;
  }

  has(kind: string): boolean {
    return this.descriptors.has(kind);
  }

  get(kind: string): PartDescriptor | undefined {
    return this.descriptors.get(kind);
  }

  require(kind: string): PartDescriptor {
    const descriptor = this.descriptors.get(kind);
    if (!descriptor) throw new Error(`未注册的 PartDescriptor: ${kind}`);
    return descriptor;
  }

  kinds(): string[] {
    return [...this.descriptors.keys()].sort();
  }
}

/**
 * 资产库：把 SceneBake 产出的 GLB 变成可复用的「零件 + footprint」。
 *
 * 两种消费方式共用同一份几何/材质所有权：
 * - 批量场景：GlbPropBuilder 把零件矩阵写进 BatchCollector，最终合成 InstancedMesh；
 * - 直放场景（如产品关卡）：instantiate() 返回共享几何的 Object3D 克隆。
 *
 * 所有权规则：库内几何/材质由 AssetLibrary.dispose() 统一释放，
 * SceneInstance / Level 的 teardown 必须通过 ownsGeometry / ownsMaterial 跳过它们。
 */

import * as THREE from "three";
import { GLTFLoader } from "three/examples/jsm/loaders/GLTFLoader.js";
import { aabbFromBox, vec3 } from "scene-framework";
import {
  applyProceduralSurface,
  createSurfaceCache,
  readSurfaceExtras,
  type SurfaceCache,
  type SurfaceExtras,
} from "./surfaces.js";
import {
  buildOpticalMaterial,
  opticalTierVariants,
  readOpticalExtras,
  renderPolicyOf,
  type ClassPolicyOverrides,
  type OpticalExtras,
} from "./materialBuilder.js";

/** 归一化后的资产包围盒：XZ 居中、min.y=0（SceneBake prop 契约）。 */
export interface AssetFootprint {
  readonly size: readonly [number, number, number];
  readonly center: readonly [number, number, number];
}

export interface AssetPart {
  readonly geometry: THREE.BufferGeometry;
  readonly material: THREE.Material;
  /** 相对资产根节点的矩阵（列主序）。 */
  readonly matrix: readonly number[];
}

export interface AssetPrefab {
  readonly id: string;
  readonly parts: readonly AssetPart[];
  readonly footprint: AssetFootprint;
}

export interface AssetSource {
  readonly id: string;
  readonly url: string;
  /**
   * 可选的 LOD 变体（层级 → 变体 url）。主件 `id` 仍走 `url`；
   * 未提供某层级变体时，`prefabForLevel` 回退主件。
   */
  readonly lod?: Readonly<Record<string, string>>;
}

/** 框架 LOD 层级：与产品侧 detailTier 映射后的 high/medium/low 对齐。 */
export type AssetLodLevel = 'high' | 'medium' | 'low';

export interface LoadedAssetModel {
  readonly scene: THREE.Object3D;
  readonly footprint?: AssetFootprint;
}

export type AssetLoader = (url: string) => Promise<LoadedAssetModel>;

/** 材质替换策略：返回 null 表示沿用 GLB 自带材质。 */
export type AssetMaterialResolver = (
  assetId: string,
  material: THREE.Material,
  index: number,
) => THREE.Material | null;

/**
 * 表面重映射：在烘贴图**之前**改 `extras.surface`（换预设、调法线强度、改平铺）。
 *
 * 与 `resolveMaterial` 的分工：这里改的是「贴图怎么烘」，那里改的是「材质怎么用」。
 * 放在烘之前是为了让一次加载只烘一份贴图，避免二次重烘。
 * 带 `material` 是为了让调用方能按材质名（例如集装箱的 `m_tint`）区别对待。
 */
export type AssetSurfaceResolver = (
  assetId: string,
  surface: SurfaceExtras,
  material: THREE.Material,
) => SurfaceExtras;

/**
 * 材质后处理：库内每个材质成型后调用一次，**包括 tint 产生的克隆**。
 *
 * 与 `resolveMaterial` 的分工：那个负责"换材质"，这个负责"在原地增强材质"
 * （挂着色器层、改参数）。克隆之所以必须再走一遍，是因为 `Material.copy()`
 * 不复制 `onBeforeCompile`，只在源材质上装的着色器层到不了克隆。
 */
export type AssetMaterialTreatment = (assetId: string, material: THREE.Material) => void;

export interface AssetLibraryOptions {
  readonly loader?: AssetLoader;
  readonly resolveMaterial?: AssetMaterialResolver;
  /** 烘贴图前的表面重映射；不给了就照 GLB 的 extras.surface 原样还原。 */
  readonly resolveSurface?: AssetSurfaceResolver;
  /** 材质成型后的原地增强（含 tint 克隆）。 */
  readonly treatMaterial?: AssetMaterialTreatment;
  /**
   * 是否按 material.extras.surface 现场生成程序化贴图。
   * 默认 true：SceneBake 默认 textures=none，视觉等同靠这一层还原。
   */
  readonly proceduralSurfaces?: boolean;
  /**
   * 共享表面贴图缓存（如产品侧的字节预算 LRU 单例）。传入后本库只借用、不释放；
   * 缺省自建 `createSurfaceCache()` 并由 `dispose()` 统一释放。
   */
  readonly surfaces?: SurfaceCache;
  /** 光学材质（coated/transmissive…）注入的环境反射贴图；缺省不注入。 */
  readonly environment?: THREE.Texture | null;
  /** 按光学类覆写默认渲染策略（画质档定制）；缺省用 OPTICAL_CLASS_DEFAULTS。 */
  readonly classDefaults?: ClassPolicyOverrides;
}

interface GltfJsonWithFootprint {
  scenes?: { extras?: { footprint?: { size?: number[]; center?: number[] } } }[];
}

/** 默认加载器：GLTFLoader + scenes[0].extras.footprint。 */
export function createGltfAssetLoader(): AssetLoader {
  const loader = new GLTFLoader();
  return async (url) => {
    const gltf = await loader.loadAsync(url);
    const json = (gltf.parser as unknown as { json?: GltfJsonWithFootprint }).json;
    const raw = json?.scenes?.[0]?.extras?.footprint;
    const footprint =
      raw && Array.isArray(raw.size) && Array.isArray(raw.center)
        ? {
            size: [raw.size[0]!, raw.size[1]!, raw.size[2]!] as [number, number, number],
            center: [raw.center[0]!, raw.center[1]!, raw.center[2]!] as [number, number, number],
          }
        : undefined;
    return { scene: gltf.scene, footprint };
  };
}

/** 从场景几何反推 footprint（旧资产没有 extras 时的兜底）。 */
function measureFootprint(scene: THREE.Object3D): AssetFootprint {
  scene.updateMatrixWorld(true);
  const box = new THREE.Box3().setFromObject(scene);
  const size = new THREE.Vector3();
  const center = new THREE.Vector3();
  box.getSize(size);
  box.getCenter(center);
  return {
    size: [size.x, size.y, size.z],
    center: [center.x, center.y, center.z],
  };
}

export interface AssetInstantiateOptions {
  /**
   * 只重着色名为 `m_tint` 的材质（集装箱箱体这类「同一几何、多颜色实例」）。
   * 按颜色缓存克隆材质：8 种颜色最多 8 份，不随实例数增长。
   */
  readonly tint?: THREE.ColorRepresentation;
  /** LOD 层级：缺省 high（主件）；medium/low 优先用已加载变体，缺变体回退主件。 */
  readonly lod?: AssetLodLevel;
}

export interface AssetLoadOptions {
  /** 同时在飞的加载数上限；默认 6。 */
  readonly concurrency?: number;
}

export class AssetLibrary {
  private readonly prefabs = new Map<string, AssetPrefab>();
  /** 已登记但未必已加载的 id → url；register 只写这张表，不发请求。 */
  private readonly sources = new Map<string, string>();
  /** 已登记的变体：id → (层级 → 变体 url)。 */
  private readonly lodSources = new Map<string, Readonly<Record<string, string>>>();
  /** 已加载的变体：id → (层级 → 变体 prefab)；主件在 `prefabs`。 */
  private readonly lodPrefabs = new Map<string, Map<AssetLodLevel, AssetPrefab>>();
  private readonly inFlight = new Map<string, Promise<void>>();
  private readonly geometries = new Set<THREE.BufferGeometry>();
  private readonly materials = new Set<THREE.Material>();
  private readonly tintedMaterials = new Map<string, THREE.MeshStandardMaterial>();
  private readonly surfaceDisposers: (() => void)[] = [];
  private readonly surfaced = new WeakSet<THREE.Material>();
  /** 程序化贴图按 (preset+参数+尺寸+平铺) 共享：1575 个材质只用 7 种预设，不共享就重复烘几百次。 */
  private readonly surfaces: SurfaceCache;
  /** 仅自建缓存归本库释放；注入的共享缓存由注入方持有（不能在 dispose 里顺手清掉）。 */
  private readonly ownsSurfaces: boolean;
  private readonly loader: AssetLoader;
  private readonly resolveMaterial?: AssetMaterialResolver;
  private readonly resolveSurface?: AssetSurfaceResolver;
  private readonly treatMaterial?: AssetMaterialTreatment;
  private readonly proceduralSurfaces: boolean;
  private readonly environment: THREE.Texture | null;
  private readonly classDefaults?: ClassPolicyOverrides;

  constructor(options: AssetLibraryOptions = {}) {
    this.loader = options.loader ?? createGltfAssetLoader();
    this.surfaces = options.surfaces ?? createSurfaceCache();
    this.ownsSurfaces = options.surfaces === undefined;
    this.resolveMaterial = options.resolveMaterial;
    this.resolveSurface = options.resolveSurface;
    this.treatMaterial = options.treatMaterial;
    this.proceduralSurfaces = options.proceduralSurfaces ?? true;
    this.environment = options.environment ?? null;
    this.classDefaults = options.classDefaults;
  }

  /**
   * 登记可加载资产（id → url），**不发起任何请求**。
   *
   * 启动阶段应该只调它：真正要用的件由场景在构建时按需 `load(ids)`，
   * 一次性 preload 全部会把「场景用到几件」放大成「库存有多少件」。
   */
  register(sources: readonly AssetSource[]): void {
    for (const source of sources) {
      if (!this.sources.has(source.id)) this.sources.set(source.id, source.url);
      if (source.lod && Object.keys(source.lod).length > 0) {
        this.lodSources.set(source.id, source.lod);
      }
    }
  }

  /** 已登记（可能有 url 但尚未解出 prefab）。 */
  knows(id: string): boolean {
    return this.sources.has(id) || this.prefabs.has(id);
  }

  /**
   * 并发上限内加载指名资产；同一 id 正在加载时复用同一个 Promise。
   * 只拉 `ids` 里的件，未登记或加载失败都会指名 id 抛错。
   */
  async load(ids: readonly string[], options: AssetLoadOptions = {}): Promise<void> {
    const queue = [...new Set(ids)].filter(
      (id) => !this.prefabs.has(id) || !this.lodPrefabs.has(id),
    );
    const concurrency = Math.max(1, options.concurrency ?? 6);
    let cursor = 0;
    const workers = Array.from({ length: Math.min(concurrency, queue.length) }, async () => {
      while (cursor < queue.length) {
        const id = queue[cursor++]!;
        await this.loadOne(id);
      }
    });
    await Promise.all(workers);
  }

  /** 变体在飞键：`id@level`，与主件 `id` 分开去重。 */
  private lodFlightKey(id: string, level: AssetLodLevel): string {
    return `${id}@${level}`;
  }

  private async loadOne(id: string): Promise<void> {
    await this.loadMain(id);
    const lod = this.lodSources.get(id);
    if (!lod) return;
    const levels: AssetLodLevel[] = ['medium', 'low'];
    await Promise.all(
      levels.map(async (level) => {
        const url = lod[level];
        if (!url) return;
        await this.loadVariant(id, level, url);
      }),
    );
  }

  private loadMain(id: string): Promise<void> {
    if (this.prefabs.has(id)) return Promise.resolve();
    const running = this.inFlight.get(id);
    if (running) return running;
    const url = this.sources.get(id);
    if (!url) {
      return Promise.reject(
        new Error(`AssetLibrary: 资产 ${id} 未登记（先 register(sources) 再 load([...])）`),
      );
    }
    const task = this.loader(url)
      .then((loaded) => {
        this.prefabs.set(id, this.buildPrefab(id, loaded));
      })
      .catch((error: unknown) => {
        const detail = error instanceof Error ? error.message : String(error);
        throw new Error(`AssetLibrary: 资产 ${id} 加载失败（${url}）：${detail}`);
      })
      .finally(() => {
        this.inFlight.delete(id);
      });
    this.inFlight.set(id, task);
    return task;
  }

  private async loadVariant(id: string, level: AssetLodLevel, url: string): Promise<void> {
    const existing = this.lodPrefabs.get(id)?.get(level);
    if (existing) return;
    const key = this.lodFlightKey(id, level);
    const running = this.inFlight.get(key);
    if (running) return running;
    const task = this.loader(url)
      .then((loaded) => {
        const prefab = this.buildPrefab(`${id}@${level}`, loaded);
        let map = this.lodPrefabs.get(id);
        if (!map) {
          map = new Map();
          this.lodPrefabs.set(id, map);
        }
        map.set(level, prefab);
      })
      .catch((error: unknown) => {
        const detail = error instanceof Error ? error.message : String(error);
        // 变体缺失/加载失败不阻断主件：记一笔并回退主件，不把整图打掉。
        console.warn(`[AssetLibrary] LOD 变体 ${key} 不可用，回退主件：${detail}`);
      })
      .finally(() => {
        this.inFlight.delete(key);
      });
    this.inFlight.set(key, task);
    return task;
  }

  /** 全量预载：登记 + 加载全部。批量工具/离线校验用；产品启动应改用 register + 按需 load。 */
  async preload(sources: readonly AssetSource[], options: AssetLoadOptions = {}): Promise<void> {
    this.register(sources);
    await this.load(
      sources.map((source) => source.id),
      options,
    );
  }

  /** 同步登记已加载模型（测试或自建 loader 的入口）。 */
  add(id: string, loaded: LoadedAssetModel): AssetPrefab {
    if (this.prefabs.has(id)) return this.prefabs.get(id)!;
    const prefab = this.buildPrefab(id, loaded);
    this.prefabs.set(id, prefab);
    return prefab;
  }

  /** 把已加载模型编译成 prefab（主件/变体共用）；几何/材质登记进本库随库释放。 */
  private buildPrefab(id: string, loaded: LoadedAssetModel): AssetPrefab {
    loaded.scene.updateMatrixWorld(true);

    const rootInverse = new THREE.Matrix4().copy(loaded.scene.matrixWorld).invert();
    const parts: AssetPart[] = [];
    let materialIndex = 0;

    loaded.scene.traverse((object) => {
      const mesh = object as THREE.Mesh;
      if ((mesh as unknown as { isMesh?: boolean }).isMesh !== true || !mesh.geometry) return;
      if (Array.isArray(mesh.material)) {
        throw new Error(`AssetLibrary: 多材质网格暂不支持 (asset=${id}, mesh=${mesh.name})`);
      }
      const world = new THREE.Matrix4().copy(rootInverse).multiply(mesh.matrixWorld);
      const source = mesh.material as THREE.Material;
      this.geometries.add(mesh.geometry);
      this.materials.add(source);

      // 光学声明：缺省（null）走原路径零变化；非 opaque 类跳过程序化表面管线，
      // 由构建器注册表按 optical.class 生成对应材质与渲染策略。
      const optical = readOpticalExtras((source as THREE.Material).userData);
      const opticalActive = optical !== null && optical.class !== "opaque";
      const sourceStandard = (source as THREE.MeshStandardMaterial).isMeshStandardMaterial === true
        ? (source as THREE.MeshStandardMaterial)
        : null;

      // SceneBake 产品只带 surface 预设名；这里按同一份预设重建 albedo/normal/ORM。
      if (
        this.proceduralSurfaces &&
        !opticalActive &&
        !this.surfaced.has(source) &&
        sourceStandard
      ) {
        const surface = readSurfaceExtras((source as THREE.Material).userData);
        if (surface) {
          const resolved = this.resolveSurface
            ? this.resolveSurface(id, surface, source)
            : surface;
          this.surfaceDisposers.push(
            applyProceduralSurface(sourceStandard, resolved, this.surfaces),
          );
          this.surfaced.add(source);
        }
      }

      let opticalMaterial: THREE.Material | null = null;
      if (optical) {
        const built = buildOpticalMaterial(
          sourceStandard,
          optical as OpticalExtras,
          { env: this.environment, classDefaults: this.classDefaults },
        );
        opticalMaterial = built.material;
        if (opticalMaterial !== source) this.materials.add(opticalMaterial);
        for (const variant of opticalTierVariants(opticalMaterial)) this.materials.add(variant);
      }

      const resolved = this.resolveMaterial?.(id, source, materialIndex++) ?? null;
      const material = resolved ?? opticalMaterial ?? source;
      if (resolved) this.materials.add(resolved);
      this.treatMaterial?.(id, material);

      parts.push({ geometry: mesh.geometry, material, matrix: world.toArray() });
    });

    if (parts.length === 0) throw new Error(`AssetLibrary: 资产不含网格 (asset=${id})`);
    const footprint = loaded.footprint ?? measureFootprint(loaded.scene);
    return { id, parts, footprint };
  }

  has(id: string): boolean {
    return this.prefabs.has(id);
  }

  prefab(id: string): AssetPrefab | undefined {
    return this.prefabs.get(id);
  }

  /**
   * 按 LOD 层级取 prefab：medium/low 已加载变体用变体，否则回退主件。
   * high 一律取主件。未加载的主件按 `require` 口径抛错。
   */
  prefabForLevel(id: string, level: AssetLodLevel): AssetPrefab {
    if (level !== 'high') {
      const variant = this.lodPrefabs.get(id)?.get(level);
      if (variant) return variant;
    }
    return this.require(id);
  }

  require(id: string): AssetPrefab {
    const prefab = this.prefabs.get(id);
    if (!prefab) {
      const hint = this.sources.has(id)
        ? `（已登记但未加载：先 await load(['${id}'])）`
        : "（未登记：id 不在 sources 里）";
      throw new Error(`AssetLibrary: 未加载的资产 ${id}${hint}`);
    }
    return prefab;
  }

  footprint(id: string): AssetFootprint {
    return this.require(id).footprint;
  }

  ids(): string[] {
    return [...this.prefabs.keys()].sort();
  }

  /** 直接放置：共享几何/材质，返回一个以资产根为原点的 Group。 */
  instantiate(id: string, options: AssetInstantiateOptions = {}): THREE.Group {
    const prefab = this.prefabForLevel(id, options.lod ?? 'high');
    const group = new THREE.Group();
    group.name = id;
    for (const part of prefab.parts) {
      const material =
        options.tint !== undefined && part.material.name === "m_tint"
          ? this.tintedMaterial(part.material as THREE.MeshStandardMaterial, options.tint, id)
          : part.material;
      const mesh = new THREE.Mesh(part.geometry, material);
      mesh.matrixAutoUpdate = false;
      mesh.matrix.fromArray(part.matrix as number[]);
      // 投影/接收/排序读取材质携带的渲染策略（旧材质回落原口径：投影+接收+order 0）。
      const policy = renderPolicyOf(material);
      mesh.castShadow = policy.castShadow;
      mesh.receiveShadow = policy.receiveShadow;
      mesh.renderOrder = policy.renderOrder;
      group.add(mesh);
    }
    return group;
  }

  /** tint 材质按 (源材质, 颜色) 缓存；不在实例上克隆，避免每次进图泄漏。 */
  private tintedMaterial(
    source: THREE.MeshStandardMaterial,
    tint: THREE.ColorRepresentation,
    assetId: string,
  ): THREE.MeshStandardMaterial {
    const color = new THREE.Color(tint);
    const key = `${source.uuid}:${color.getHexString()}`;
    const cached = this.tintedMaterials.get(key);
    if (cached) return cached;
    const clone = source.clone();
    clone.name = `${source.name}~${color.getHexString()}`;
    clone.color.copy(color);
    // 克隆要带上渲染策略（Material.copy 会深拷 userData，这里显式保证策略字段不丢）。
    clone.userData.renderPolicy = source.userData.renderPolicy;
    clone.userData.opticalClass = source.userData.opticalClass;
    this.materials.add(clone);
    this.tintedMaterials.set(key, clone);
    // 克隆不继承 onBeforeCompile：增强层必须在这里补一遍，否则 tint 件会比同款"少一层旧"。
    this.treatMaterial?.(assetId, clone);
    return clone;
  }

  /** 把 footprint 变成世界 AABB（支持旋转/缩放）。 */
  footprintAabb(id: string, matrix: THREE.Matrix4): { min: { x: number; y: number; z: number }; max: { x: number; y: number; z: number } } {
    const footprint = this.footprint(id);
    return aabbFromBox(
      matrix.toArray(),
      vec3(footprint.size[0], footprint.size[1], footprint.size[2]),
      vec3(footprint.center[0], footprint.center[1], footprint.center[2]),
    );
  }

  ownsGeometry(geometry: THREE.BufferGeometry): boolean {
    return this.geometries.has(geometry);
  }

  ownsMaterial(material: THREE.Material): boolean {
    return this.materials.has(material);
  }

  dispose(): void {
    // 先拆程序化贴图（共享缓存统一释放），再释放材质本身。
    for (const dispose of this.surfaceDisposers) dispose();
    this.surfaceDisposers.length = 0;
    if (this.ownsSurfaces) this.surfaces.dispose();
    for (const geometry of this.geometries) geometry.dispose();
    for (const material of this.materials) material.dispose();
    this.geometries.clear();
    this.materials.clear();
    this.tintedMaterials.clear();
    this.prefabs.clear();
    this.lodPrefabs.clear();
    this.sources.clear();
    this.lodSources.clear();
    this.inFlight.clear();
  }
}

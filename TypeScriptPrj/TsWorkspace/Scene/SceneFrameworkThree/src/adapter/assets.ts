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
import { applyProceduralSurface, readSurfaceExtras } from "./surfaces.js";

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
}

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

export interface AssetLibraryOptions {
  readonly loader?: AssetLoader;
  readonly resolveMaterial?: AssetMaterialResolver;
  /**
   * 是否按 material.extras.surface 现场生成程序化贴图。
   * 默认 true：SceneBake 默认 textures=none，视觉等同靠这一层还原。
   */
  readonly proceduralSurfaces?: boolean;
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
}

export class AssetLibrary {
  private readonly prefabs = new Map<string, AssetPrefab>();
  private readonly geometries = new Set<THREE.BufferGeometry>();
  private readonly materials = new Set<THREE.Material>();
  private readonly tintedMaterials = new Map<string, THREE.MeshStandardMaterial>();
  private readonly surfaceDisposers: (() => void)[] = [];
  private readonly surfaced = new WeakSet<THREE.Material>();
  private readonly loader: AssetLoader;
  private readonly resolveMaterial?: AssetMaterialResolver;
  private readonly proceduralSurfaces: boolean;

  constructor(options: AssetLibraryOptions = {}) {
    this.loader = options.loader ?? createGltfAssetLoader();
    this.resolveMaterial = options.resolveMaterial;
    this.proceduralSurfaces = options.proceduralSurfaces ?? true;
  }

  /** 并行预载；同一 id 重复调用直接复用。 */
  async preload(sources: readonly AssetSource[]): Promise<void> {
    await Promise.all(
      sources.map(async (source) => {
        if (this.prefabs.has(source.id)) return;
        this.add(source.id, await this.loader(source.url));
      }),
    );
  }

  /** 同步登记已加载模型（测试或自建 loader 的入口）。 */
  add(id: string, loaded: LoadedAssetModel): AssetPrefab {
    if (this.prefabs.has(id)) return this.prefabs.get(id)!;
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

      // SceneBake 产品只带 surface 预设名；这里按同一份预设重建 albedo/normal/ORM。
      if (
        this.proceduralSurfaces &&
        !this.surfaced.has(source) &&
        (source as THREE.MeshStandardMaterial).isMeshStandardMaterial === true
      ) {
        const surface = readSurfaceExtras((source as THREE.Material).userData);
        if (surface) {
          this.surfaceDisposers.push(applyProceduralSurface(source as THREE.MeshStandardMaterial, surface));
          this.surfaced.add(source);
        }
      }

      const resolved = this.resolveMaterial?.(id, source, materialIndex++) ?? null;
      const material = resolved ?? source;
      if (resolved) this.materials.add(resolved);

      parts.push({ geometry: mesh.geometry, material, matrix: world.toArray() });
    });

    if (parts.length === 0) throw new Error(`AssetLibrary: 资产不含网格 (asset=${id})`);
    const footprint = loaded.footprint ?? measureFootprint(loaded.scene);
    const prefab: AssetPrefab = { id, parts, footprint };
    this.prefabs.set(id, prefab);
    return prefab;
  }

  has(id: string): boolean {
    return this.prefabs.has(id);
  }

  prefab(id: string): AssetPrefab | undefined {
    return this.prefabs.get(id);
  }

  require(id: string): AssetPrefab {
    const prefab = this.prefabs.get(id);
    if (!prefab) throw new Error(`AssetLibrary: 未加载的资产 ${id}`);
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
    const prefab = this.require(id);
    const group = new THREE.Group();
    group.name = id;
    for (const part of prefab.parts) {
      const material =
        options.tint !== undefined && part.material.name === "m_tint"
          ? this.tintedMaterial(part.material as THREE.MeshStandardMaterial, options.tint)
          : part.material;
      const mesh = new THREE.Mesh(part.geometry, material);
      mesh.matrixAutoUpdate = false;
      mesh.matrix.fromArray(part.matrix as number[]);
      mesh.castShadow = true;
      mesh.receiveShadow = true;
      group.add(mesh);
    }
    return group;
  }

  /** tint 材质按 (源材质, 颜色) 缓存；不在实例上克隆，避免每次进图泄漏。 */
  private tintedMaterial(source: THREE.MeshStandardMaterial, tint: THREE.ColorRepresentation): THREE.MeshStandardMaterial {
    const color = new THREE.Color(tint);
    const key = `${source.uuid}:${color.getHexString()}`;
    const cached = this.tintedMaterials.get(key);
    if (cached) return cached;
    const clone = source.clone();
    clone.name = `${source.name}~${color.getHexString()}`;
    clone.color.copy(color);
    this.materials.add(clone);
    this.tintedMaterials.set(key, clone);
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
    // 先拆程序化贴图（uninstall 会 dispose 三张 map），再释放材质本身。
    for (const dispose of this.surfaceDisposers) dispose();
    this.surfaceDisposers.length = 0;
    for (const geometry of this.geometries) geometry.dispose();
    for (const material of this.materials) material.dispose();
    this.geometries.clear();
    this.materials.clear();
    this.tintedMaterials.clear();
    this.prefabs.clear();
  }
}

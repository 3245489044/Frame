/**
 * 静态合批原语（基础通用框架 · 表现侧 G3）。
 *
 * 把同一根下「材质实例 / 渲染状态 / 顶点属性布局」完全一致的静态网格合并为少量 draw：
 * - 顶点在 **root 局部空间**烘焙（`inv(root.matrixWorld) * mesh.matrixWorld`，法线用 normal matrix
 *   变换并归一化），合批网格作为 root 直接子节点挂载，root 后续 scale / position / lift 照常生效；
 * - 源网格留在原父链（`visible=false` + `userData.slStaticSource=true`），包围盒测量与
 *   `releaseSubtree` 释放几何/材质仍覆盖它们；不共享几何被误 dispose；
 * - 逐顶点写入 `_PART_ID`（float，全局唯一数值 ID，按结果分配，不复用跨根）并记录三角形区间
 *   `ranges`，供射线拾取 `faceIndex → 部件引用` 与 `partHighlight` 逐部件高亮；
 * - 不满足资格（透明 / 双面 / 光学 / 多材质 / Instanced / Skinned / Morph / 自定义 drawRange /
 *   非 Float32 或交错属性 / 负行列式 / 自定义深度材质）的网格保持原样返回 null（默认 key）。

 * 逐像素等价前提：同组网格共用同一材质实例、同 castShadow/receiveShadow/layer/renderOrder、
 * 同属性布局；合批未改变任何片元的材质参数与光照输入，非高亮态 `_PART_ID` 不参与着色。
 */

import * as THREE from "three";
import { ensurePartHighlight, type PartHighlightHandle, type PartHighlightOptions } from "./partHighlight.js";

/** 合批三角形区间：一段连续三角形归属同一部件引用键。 */
export interface StaticBatchRange {
  /** 部件引用键；null 表示未归属部件的网格三角形（不进入 ranges 表，仅内部占位）。 */
  readonly partId: string | null;
  /** 合批网格内的起始三角形序号（含；以 index/3 为单位）。 */
  readonly triStart: number;
  /** 连续三角形个数。 */
  readonly triCount: number;
}

/** 单个合批网格挂接信息。 */
export interface StaticBatchInfo {
  /** 按 `triStart` 升序排列的部件区间（只含非空 partId）。 */
  readonly ranges: readonly StaticBatchRange[];
  /** 合并进本批的源网格数（≥2）。 */
  readonly sourceCount: number;
  /** 本批三角形总数。 */
  readonly triangleCount: number;
  /** 本批使用的材质（与源网格同一实例）。 */
  readonly material: THREE.Material;
  /** 合批网格几何。 */
  readonly geometry: THREE.BufferGeometry;
  /** 第 `faceIndex` 个三角形所属部件引用键；越界或该三角无部件归属返回 null。 */
  partAt(faceIndex: number): string | null;
  /** 高亮该部件（结果级生效：同一结果全部合批共享一份部件 ID 表）；传 null 清空。 */
  highlight(partId: string | null): void;
}

/** 源网格 → 合批归属（供叠加层高亮按部件节点反查）。 */
export interface StaticBatchSourceInfo {
  readonly batch: THREE.Mesh;
  readonly info: StaticBatchInfo;
  readonly partId: string | null;
}

/** 合批结果句柄。 */
export interface StaticBatchResult {
  readonly root: THREE.Object3D;
  readonly meshes: readonly THREE.Mesh[];
  readonly sources: readonly THREE.Mesh[];
  readonly info: readonly StaticBatchInfo[];
  readonly partIds: readonly string[];
  readonly sourceMeshCount: number;
  readonly mergedMeshCount: number;
  readonly triangleCount: number;
  /** 设置结果级高亮（部件引用键或 null）。 */
  highlight(partId: string | null): void;
  /** 还原：移除合批网格并释放其几何、恢复源网格显隐、卸载部件高亮增强器；幂等。 */
  dispose(): void;
}

/** 合批选项。 */
export interface StaticBatchOptions {
  readonly root: THREE.Object3D;
  /** 网格 → 部件引用键；缺省所有网格无部件归属（`_PART_ID=0`）。 */
  readonly partIdOf?: (mesh: THREE.Mesh) => string | null;
  /** 网格 → 分组键（null 表示不参与合批）；缺省 `defaultStaticBatchKeyOf`。分组还会叠加材质实例身份。 */
  readonly keyOf?: (mesh: THREE.Mesh) => string | null;
  /** 是否写入 `_PART_ID` 并启用逐部件高亮（默认 true）。 */
  readonly preserveParts?: boolean;
  readonly highlight?: PartHighlightOptions;
  /** 起批最小源网格数（默认 2；1 个不产生 draw 收益，保持原样）。 */
  readonly minGroupSize?: number;
  readonly namePrefix?: string;
}

const BATCH_INFO = new WeakMap<THREE.Object3D, StaticBatchInfo>();
const SOURCE_META = new WeakMap<THREE.Object3D, StaticBatchSourceInfo>();

/** 读取对象的合批信息（非合批网格返回 null）。 */
export function getStaticBatchInfo(object: THREE.Object3D | null | undefined): StaticBatchInfo | null {
  if (!object) return null;
  return BATCH_INFO.get(object) ?? null;
}

/** 射线命中合批网格时的部件查询：`faceIndex` 越界 / 非合批返回 null。 */
export function getStaticBatchPartAt(object: THREE.Object3D | null | undefined, faceIndex: number): string | null {
  const info = getStaticBatchInfo(object);
  if (!info || !Number.isFinite(faceIndex) || faceIndex < 0) return null;
  return info.partAt(Math.trunc(faceIndex));
}

/** 源网格的合批归属（非合批源返回 null）。 */
export function staticBatchSourceOf(object: THREE.Object3D | null | undefined): StaticBatchSourceInfo | null {
  if (!object) return null;
  return SOURCE_META.get(object) ?? null;
}

/** 源网格是否被静态合批吸收（原网格隐藏保留）。 */
export function isStaticBatchSource(object: THREE.Object3D | null | undefined): boolean {
  return staticBatchSourceOf(object) !== null;
}

function isBatchEligibleMesh(mesh: THREE.Mesh): boolean {
  if (!mesh.isMesh) return false;
  if ((mesh as THREE.SkinnedMesh).isSkinnedMesh) return false;
  if ((mesh as THREE.InstancedMesh).isInstancedMesh) return false;
  if ((mesh as unknown as { isBatchedMesh?: boolean }).isBatchedMesh) return false;
  if (!mesh.visible) return false;
  if (mesh.morphTargetInfluences && mesh.morphTargetInfluences.length > 0) return false;
  const custom = mesh as unknown as { customDepthMaterial?: unknown; customDistanceMaterial?: unknown };
  if (custom.customDepthMaterial || custom.customDistanceMaterial) return false;
  const geometry = mesh.geometry as THREE.BufferGeometry | undefined;
  if (!geometry || !geometry.getAttribute("position")) return false;
  if (geometry.morphAttributes && Object.keys(geometry.morphAttributes).length > 0) return false;
  const range = geometry.drawRange;
  if (range && (range.start !== 0 || range.count !== Infinity)) return false;
  return true;
}

function isBatchEligibleMaterial(material: THREE.Material): boolean {
  if (!material || !material.visible) return false;
  if (material.transparent) return false;
  if (material.side !== THREE.FrontSide) return false;
  if (material.depthWrite === false) return false;
  const maybeOptical = material as unknown as { transmission?: number; opacity?: number };
  if (typeof maybeOptical.transmission === "number" && maybeOptical.transmission > 0) return false;
  return true;
}

/** 属性布局签名：属性名 + 数量，排序后拼接；要求全部为普通 Float32 非归一化属性。 */
export function staticBatchAttributeLayout(geometry: THREE.BufferGeometry): string | null {
  const attributes = geometry.attributes ?? {};
  const names = Object.keys(attributes).sort();
  if (names.length === 0) return null;
  const parts: string[] = [];
  for (const name of names) {
    const attribute = attributes[name] as THREE.BufferAttribute | undefined;
    if (!attribute) return null;
    if ((attribute as unknown as { isInterleavedBufferAttribute?: boolean }).isInterleavedBufferAttribute) return null;
    if (attribute.normalized) return null;
    if (!(attribute.array instanceof Float32Array)) return null;
    if (attribute.itemSize < 1 || attribute.itemSize > 4) return null;
    parts.push(`${name}:${attribute.itemSize}`);
  }
  const index = geometry.index;
  if (index) {
    if ((index as unknown as { isInterleavedBufferAttribute?: boolean }).isInterleavedBufferAttribute) return null;
    if (!(index.array instanceof Uint32Array || index.array instanceof Uint16Array || index.array instanceof Uint8Array)) {
      return null;
    }
  }
  return `i${index ? 1 : 0}|${parts.join(",")}`;
}

/**
 * 默认分组键：资格过滤 + 属性布局签名；不合格返回 null（保持原网格不动）。
 * 分组时还会叠加材质实例身份，因此不同材质不会混批。
 */
export function defaultStaticBatchKeyOf(mesh: THREE.Mesh): string | null {
  if (!isBatchEligibleMesh(mesh)) return null;
  const material = mesh.material;
  if (Array.isArray(material) || !material) return null;
  if (!isBatchEligibleMaterial(material)) return null;
  const layout = staticBatchAttributeLayout(mesh.geometry);
  if (layout === null) return null;
  // 渲染状态进入分组：合批网格只保留一组状态，混批会改变阴影 / 层 / 排序 / 裁剪行为。
  const state = `c${mesh.castShadow ? 1 : 0}r${mesh.receiveShadow ? 1 : 0}l${mesh.layers.mask}o${mesh.renderOrder}f${mesh.frustumCulled ? 1 : 0}`;
  return `${layout}|${state}`;
}

interface GroupEntry {
  readonly key: string;
  readonly material: THREE.Material;
  readonly sample: THREE.Mesh;
  readonly meshes: THREE.Mesh[];
}

interface RangeInternal {
  readonly partId: string;
  readonly triStart: number;
  readonly triCount: number;
}

/** 全局单调部件数值 ID 计数器：跨结果唯一，保证共享材质上的单一 uniform 不误命中其它根。 */
let nextPartNumber = 1;
const PART_NUMBER_LIMIT = 16_000_000;

function allocatePartNumber(): number {
  if (nextPartNumber >= PART_NUMBER_LIMIT) nextPartNumber = 1;
  return nextPartNumber++;
}

function partAtInRanges(ranges: readonly RangeInternal[], faceIndex: number): string | null {
  let lo = 0;
  let hi = ranges.length - 1;
  while (lo <= hi) {
    const mid = (lo + hi) >> 1;
    const range = ranges[mid]!;
    if (faceIndex < range.triStart) hi = mid - 1;
    else if (faceIndex >= range.triStart + range.triCount) lo = mid + 1;
    else return range.partId;
  }
  return null;
}

const scratchPosition = new THREE.Vector3();
const scratchNormal = new THREE.Vector3();
const scratchMatrix = new THREE.Matrix4();
const scratchNormalMatrix = new THREE.Matrix3();

/**
 * 构建静态合批。返回结果句柄；没有可合批分组时返回空结果（`meshes=[]`，不抛错）。
 */
export function buildStaticBatch(options: StaticBatchOptions): StaticBatchResult {
  const { root } = options;
  const preserveParts = options.preserveParts !== false;
  const minGroupSize = Math.max(2, options.minGroupSize ?? 2);
  const namePrefix = options.namePrefix ?? "sl-static-batch";
  const keyOf = options.keyOf ?? defaultStaticBatchKeyOf;
  const partIdOf = options.partIdOf;

  const emptyResult = (): StaticBatchResult => ({
    root,
    meshes: [],
    sources: [],
    info: [],
    partIds: [],
    sourceMeshCount: 0,
    mergedMeshCount: 0,
    triangleCount: 0,
    highlight: () => undefined,
    dispose: () => undefined,
  });

  if (!root || (root as THREE.Mesh).isMesh) return emptyResult();
  root.updateMatrixWorld(true);

  const rootInverse = scratchMatrix.copy(root.matrixWorld).invert().clone();
  const groupsByMaterial = new Map<THREE.Material, Map<string, GroupEntry>>();
  const meshPartId = new Map<THREE.Mesh, string | null>();
  const allMeshes: THREE.Mesh[] = [];

  root.traverse((object) => {
    const mesh = object as THREE.Mesh;
    if (!mesh.isMesh) return;
    if (isStaticBatchSource(mesh)) return;
    allMeshes.push(mesh);
    const key = keyOf(mesh);
    if (key === null || key === undefined) return;
    const material = mesh.material;
    if (Array.isArray(material) || !material) return;
    if (mesh.matrixWorld.determinant() <= 0) return;
    let byKey = groupsByMaterial.get(material);
    if (!byKey) {
      byKey = new Map();
      groupsByMaterial.set(material, byKey);
    }
    let entry = byKey.get(key);
    if (!entry) {
      entry = { key, material, sample: mesh, meshes: [] };
      byKey.set(key, entry);
    }
    entry.meshes.push(mesh);
  });

  const partNumberByPartId = new Map<string, number>();
  const partNumberFor = (partId: string | null): number => {
    if (!preserveParts || !partId) return 0;
    let existing = partNumberByPartId.get(partId);
    if (existing === undefined) {
      existing = allocatePartNumber();
      partNumberByPartId.set(partId, existing);
    }
    return existing;
  };
  const resolvePartId = (mesh: THREE.Mesh): string | null => {
    let cached = meshPartId.get(mesh);
    if (cached === undefined) {
      cached = partIdOf ? partIdOf(mesh) : null;
      meshPartId.set(mesh, cached);
    }
    return cached;
  };

  const batches: THREE.Mesh[] = [];
  const sources: THREE.Mesh[] = [];
  const infos: StaticBatchInfo[] = [];
  const handles: PartHighlightHandle[] = [];
  let triangleCount = 0;

  const applyHighlight = (partId: string | null): void => {
    let partNumber = -1;
    if (partId) {
      const assigned = partNumberByPartId.get(partId);
      if (assigned !== undefined) partNumber = assigned;
    }
    for (const handle of handles) handle.setPartNumber(partNumber < 0 ? null : partNumber);
  };

  let batchOrdinal = 0;
  for (const byKey of groupsByMaterial.values()) {
    for (const entry of byKey.values()) {
      if (entry.meshes.length < minGroupSize) continue;
      const sampleGeometry = entry.sample.geometry;
      const layout = staticBatchAttributeLayout(sampleGeometry);
      if (layout === null) continue;
      const names = Object.keys(sampleGeometry.attributes).sort();
      const layoutSpecs = names.map((name) => ({
        name,
        itemSize: sampleGeometry.getAttribute(name).itemSize as number,
      }));

      // 统计顶点 / 索引规模
      let totalVertices = 0;
      let totalIndices = 0;
      for (const mesh of entry.meshes) {
        const geometry = mesh.geometry;
        const vertCount = geometry.getAttribute("position").count;
        totalVertices += vertCount;
        totalIndices += geometry.index ? geometry.index.count : vertCount;
      }
      if (totalVertices === 0 || totalIndices === 0) continue;

      const attributeArrays = new Map<string, Float32Array>();
      for (const spec of layoutSpecs) {
        attributeArrays.set(spec.name, new Float32Array(totalVertices * spec.itemSize));
      }
      const partAttributeArray = new Float32Array(totalVertices);
      const indexArray = new Uint32Array(totalIndices);

      const ranges: RangeInternal[] = [];
      let vertexOffset = 0;
      let indexCursor = 0;

      for (const mesh of entry.meshes) {
        const geometry = mesh.geometry;
        const vertCount = geometry.getAttribute("position").count;
        const relative = new THREE.Matrix4().multiplyMatrices(rootInverse, mesh.matrixWorld);
        scratchNormalMatrix.getNormalMatrix(relative);
        const relativeElements = relative.elements;

        for (const spec of layoutSpecs) {
          const source = geometry.getAttribute(spec.name) as THREE.BufferAttribute;
          const sourceArray = source.array as Float32Array;
          const target = attributeArrays.get(spec.name)!;
          const itemSize = spec.itemSize;
          if (spec.name === "position") {
            for (let v = 0; v < vertCount; v += 1) {
              const base = v * itemSize;
              const x = sourceArray[base] ?? 0;
              const y = sourceArray[base + 1] ?? 0;
              const z = sourceArray[base + 2] ?? 0;
              const out = (vertexOffset + v) * itemSize;
              scratchPosition.set(x, y, z).applyMatrix4(relative);
              target[out] = scratchPosition.x;
              target[out + 1] = scratchPosition.y;
              target[out + 2] = scratchPosition.z;
              for (let k = 3; k < itemSize; k += 1) target[out + k] = sourceArray[base + k] ?? 0;
              void relativeElements;
            }
          } else if (spec.name === "normal") {
            for (let v = 0; v < vertCount; v += 1) {
              const base = v * itemSize;
              const x = sourceArray[base] ?? 0;
              const y = sourceArray[base + 1] ?? 0;
              const z = sourceArray[base + 2] ?? 0;
              const out = (vertexOffset + v) * itemSize;
              scratchNormal.set(x, y, z).applyMatrix3(scratchNormalMatrix);
              const lengthSq = scratchNormal.lengthSq();
              if (lengthSq > 0) scratchNormal.multiplyScalar(1 / Math.sqrt(lengthSq));
              target[out] = scratchNormal.x;
              target[out + 1] = scratchNormal.y;
              target[out + 2] = scratchNormal.z;
              for (let k = 3; k < itemSize; k += 1) target[out + k] = sourceArray[base + k] ?? 0;
            }
          } else {
            target.set(sourceArray.subarray(0, vertCount * itemSize), vertexOffset * itemSize);
          }
        }

        const partId = resolvePartId(mesh);
        const partNumber = partNumberFor(partId);
        if (partNumber !== 0) {
          partAttributeArray.fill(partNumber, vertexOffset, vertexOffset + vertCount);
        }

        const triangleStart = indexCursor / 3;
        const sourceIndex = geometry.index;
        const triVertexCount = sourceIndex ? sourceIndex.count : vertCount;
        if (sourceIndex) {
          const indexArraySource = sourceIndex.array as Uint16Array | Uint32Array | Uint8Array;
          for (let i = 0; i < sourceIndex.count; i += 1) {
            indexArray[indexCursor + i] = indexArraySource[i]! + vertexOffset;
          }
        } else {
          for (let i = 0; i < vertCount; i += 1) {
            indexArray[indexCursor + i] = i + vertexOffset;
          }
        }
        const triCount = Math.floor(triVertexCount / 3);
        if (partId && triCount > 0) {
          ranges.push({ partId, triStart: triangleStart, triCount });
        }
        indexCursor += triVertexCount;
        vertexOffset += vertCount;
      }

      const merged = new THREE.BufferGeometry();
      for (const spec of layoutSpecs) {
        merged.setAttribute(spec.name, new THREE.BufferAttribute(attributeArrays.get(spec.name)!, spec.itemSize));
      }
      if (preserveParts) {
        merged.setAttribute("_PART_ID", new THREE.BufferAttribute(partAttributeArray, 1));
      }
      merged.setIndex(new THREE.BufferAttribute(indexArray, 1));
      merged.computeBoundingBox();
      merged.computeBoundingSphere();

      const batch = new THREE.Mesh(merged, entry.material);
      batch.name = `${namePrefix}:${batchOrdinal}`;
      batchOrdinal += 1;
      batch.castShadow = entry.sample.castShadow;
      batch.receiveShadow = entry.sample.receiveShadow;
      batch.layers.mask = entry.sample.layers.mask;
      batch.renderOrder = entry.sample.renderOrder;
      batch.frustumCulled = entry.sample.frustumCulled;
      batch.matrixAutoUpdate = false;
      batch.updateMatrix();

      const batchTriangles = Math.floor(totalIndices / 3);
      triangleCount += batchTriangles;
      const info: StaticBatchInfo = {
        ranges: ranges.map((range) => ({ partId: range.partId, triStart: range.triStart, triCount: range.triCount })),
        sourceCount: entry.meshes.length,
        triangleCount: batchTriangles,
        material: entry.material,
        geometry: merged,
        partAt: (faceIndex: number) => partAtInRanges(ranges, faceIndex),
        highlight: (partId: string | null) => applyHighlight(partId),
      };

      for (const mesh of entry.meshes) {
        SOURCE_META.set(mesh, { batch, info, partId: resolvePartId(mesh) });
        mesh.visible = false;
        (mesh.userData as Record<string, unknown>).slStaticSource = true;
        sources.push(mesh);
      }
      BATCH_INFO.set(batch, info);
      batches.push(batch);
      infos.push(info);
      root.add(batch);

      if (preserveParts && partNumberByPartId.size > 0) {
        const handle = ensurePartHighlight(entry.material, options.highlight);
        if (handle) handles.push(handle);
      }
    }
  }

  if (batches.length === 0) {
    // 无分组可合并：不留下任何副作用（源网格未被改动）。
    return emptyResult();
  }

  let disposed = false;
  return {
    root,
    meshes: batches,
    sources,
    info: infos,
    partIds: [...partNumberByPartId.keys()],
    sourceMeshCount: sources.length,
    mergedMeshCount: batches.length,
    triangleCount,
    highlight: applyHighlight,
    dispose: () => {
      if (disposed) return;
      disposed = true;
      applyHighlight(null);
      for (const handle of handles) {
        try {
          handle.dispose();
        } catch {
          /* 单句柄释放失败不阻断其余回收 */
        }
      }
      handles.length = 0;
      for (const batch of batches) {
        BATCH_INFO.delete(batch);
        batch.removeFromParent();
        (batch.geometry as THREE.BufferGeometry).dispose();
      }
      for (const source of sources) {
        SOURCE_META.delete(source);
        delete (source.userData as Record<string, unknown>).slStaticSource;
        source.visible = true;
      }
    },
  };
}
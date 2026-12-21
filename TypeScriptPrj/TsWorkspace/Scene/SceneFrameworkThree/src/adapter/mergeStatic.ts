/**
 * 跨几何按材质合并：把"同一个材质、同一块区域"的实例烘成一张静态网格。
 *
 * 为什么需要（这是本工程 1,438 次提交里最大的一块）：
 * `compactAssetInstances` 的判等键是 `geometry.uuid | material.uuid`——只有**同一份几何**
 * 的重复实例才能并进一批。可资产库里 1,150 个 GLB 各自是独立几何，两个不同型号的集装箱
 * 即使材质完全一样，也永远是两批。于是"压到 1,438 批"其实停在"每个资产型号一批"，
 * 材质维度上的合并从没发生过。
 *
 * 这里改的正是这个维度：把每个实例的矩阵**烘进顶点**，不同几何因此可以共存于一张网格。
 * 代价与边界必须说清楚：
 *
 * - **显存换提交**：实例化时 1 份几何被 N 次引用，烘完是 N 份顶点。所以有 `maxVertices`
 *   与 `maxTotalVertices` 两道闸，超了就整组跳过并记账（`skippedGroups`），不做部分合并——
 *   半合并的组在诊断时最难解释。
 * - **剔除粒度降到"块"**：合并后的网格按落点切块，块内一个包围盒。实例级剔除因此消失，
 *   只剩块级；块边长是显式的（`chunkSize`），0 表示不切块（等于放弃剔除）。
 * - **只处理可烘的属性**：position / normal / uv 之外的属性（骨骼权重、顶点色等）一律跳过，
 *   因为属性集不一致时顶点流无法对齐。
 *
 * 与 `batchStaticMeshes` 是"先后"关系而不是替代：那个把离散小件收成实例流，这个把实例流
 * 按材质压成一块。`?merge=0` 可以单变量关掉这一层。
 */

import * as THREE from "three";
import { renderPolicyOf } from "./materialBuilder.js";
import { freezeStatic } from "./staticFreeze.js";

/** 允许烘焙的属性集；出现其它属性就跳过该件（见文件头"只处理可烘的属性"）。 */
const BAKABLE = ["position", "normal", "uv"] as const;

export interface MergeStats {
  /** 参与合并的材质/属性/块组合数（跳过的也计入）。 */
  groups: number;
  /** 被吃掉的 InstancedMesh 数（= 合并前的提交数）。 */
  batches: number;
  /** 合并后新增的 Mesh 数（= 合并后的提交数）。 */
  meshes: number;
  /** 烘进顶点的顶点总数。 */
  vertices: number;
  /** 因顶点预算不足或属性不支持而整组跳过的组数。 */
  skippedGroups: number;
  /** 因同样原因跳过的 InstancedMesh 数（诊断用：等于"还留着多少批"）。 */
  skippedBatches: number;
  /** 分块边长（米）。 */
  chunkSize: number;
}

export interface MergeOptions {
  /** 空间分块边长（米）；合并后每块一个网格，块是剔除单位。0 = 不切块。 */
  readonly chunkSize?: number;
  /** 单张合并网格的顶点上限（默认 24 万，约 5.7 MB 顶点数据）。 */
  readonly maxVertices?: number;
  /** 全部合并网格的顶点预算（默认 200 万，约 48 MB）；超预算的组直接跳过。 */
  readonly maxTotalVertices?: number;
}

/** 一个实例的定位：哪一批、第几个实例。合并以实例为粒度，不以批为粒度。 */
interface Entry {
  batch: THREE.InstancedMesh;
  instance: number;
}

interface Group {
  material: THREE.Material;
  castShadow: boolean;
  receiveShadow: boolean;
  layerMask: number;
  entries: Entry[];
  /** 该组的顶点数（预扫描时算好，用来判预算）。 */
  vertices: number;
  /** 该组的索引数（同上）。 */
  indices: number;
  chunkKey: string;
}

function attributeSignature(geometry: THREE.BufferGeometry): string {
  const names = Object.keys(geometry.attributes).sort();
  return names.map((name) => `${name}:${geometry.attributes[name].itemSize}`).join(",");
}

/** 能否烘焙：属性集只含可烘项、有 position、无 morph（蒙皮批次不会走到这里）。 */
function bakeable(geometry: THREE.BufferGeometry): boolean {
  if (!geometry.attributes.position) return false;
  if (geometry.morphAttributes && Object.keys(geometry.morphAttributes).length > 0) return false;
  for (const name of Object.keys(geometry.attributes)) {
    if (!(BAKABLE as readonly string[]).includes(name)) return false;
  }
  return true;
}

/**
 * 把一组实例烘成一张 `Mesh`。
 *
 * 逐顶点用 `BufferAttribute.getX/getY/getZ` 而不是直读 typed array：资产几何是
 * KHR_mesh_quantization 的归一化 int16，直读拿到的是量化整数，必须走 getter 才是反量化后的
 * 浮点，矩阵里的反量化缩放也才能正确生效。
 */
function bakeGroup(group: Group, name: string): THREE.Mesh {
  const geometry0 = group.entries[0].batch.geometry;
  const hasNormal = Boolean(geometry0.attributes.normal);
  const hasUv = Boolean(geometry0.attributes.uv);

  const positions = new Float32Array(group.vertices * 3);
  const normals = hasNormal ? new Float32Array(group.vertices * 3) : undefined;
  const uvs = hasUv ? new Float32Array(group.vertices * 2) : undefined;
  const indices = new Uint32Array(group.indices);

  const matrix = new THREE.Matrix4();
  const normalMatrix = new THREE.Matrix3();
  const point = new THREE.Vector3();
  const normal = new THREE.Vector3();

  let vertexBase = 0;
  let indexBase = 0;
  for (const entry of group.entries) {
    const batch = entry.batch;
    const geometry = batch.geometry;
    const position = geometry.attributes.position;
    const normalAttr = geometry.attributes.normal;
    const uv = geometry.attributes.uv;
    const index = geometry.index;

    batch.getMatrixAt(entry.instance, matrix);
    normalMatrix.getNormalMatrix(matrix);

    for (let i = 0; i < position.count; i += 1) {
      point.set(position.getX(i), position.getY(i), position.getZ(i)).applyMatrix4(matrix);
      const offset = (vertexBase + i) * 3;
      positions[offset] = point.x;
      positions[offset + 1] = point.y;
      positions[offset + 2] = point.z;
      if (normals && normalAttr) {
        normal
          .set(normalAttr.getX(i), normalAttr.getY(i), normalAttr.getZ(i))
          .applyMatrix3(normalMatrix)
          .normalize();
        normals[offset] = normal.x;
        normals[offset + 1] = normal.y;
        normals[offset + 2] = normal.z;
      }
      if (uvs && uv) {
        uvs[(vertexBase + i) * 2] = uv.getX(i);
        uvs[(vertexBase + i) * 2 + 1] = uv.getY(i);
      }
    }

    const triangleIndices = index ? index.count : position.count;
    for (let k = 0; k < triangleIndices; k += 1) {
      indices[indexBase + k] = vertexBase + (index ? index.getX(k) : k);
    }
    vertexBase += position.count;
    indexBase += triangleIndices;
  }

  const geometry = new THREE.BufferGeometry();
  geometry.setAttribute("position", new THREE.BufferAttribute(positions, 3));
  if (normals) geometry.setAttribute("normal", new THREE.BufferAttribute(normals, 3));
  if (uvs) geometry.setAttribute("uv", new THREE.BufferAttribute(uvs, 2));
  geometry.setIndex(new THREE.BufferAttribute(indices, 1));
  geometry.computeBoundingSphere();
  geometry.computeBoundingBox();

  const mesh = new THREE.Mesh(geometry, group.material);
  mesh.name = name;
  mesh.castShadow = group.castShadow;
  mesh.receiveShadow = group.receiveShadow;
  mesh.layers.mask = group.layerMask;
  mesh.updateMatrix();
  return mesh;
}

/**
 * 把场景里"同材质、同区域"的实例烘成静态网格，返回账目。
 *
 * 调用时机必须在**压实之后**（有 InstancedMesh 可吃）且**裁撤建表之前**（否则 culler 会记住
 * 即将被移除的批次）。
 */
export function mergeStaticBatches(root: THREE.Object3D, options: MergeOptions = {}): MergeStats {
  const chunkSize = Math.max(0, options.chunkSize ?? 0);
  const maxVertices = Math.max(1, options.maxVertices ?? 240_000);
  const maxTotalVertices = Math.max(1, options.maxTotalVertices ?? 2_000_000);
  const empty: MergeStats = {
    groups: 0,
    batches: 0,
    meshes: 0,
    vertices: 0,
    skippedGroups: 0,
    skippedBatches: 0,
    chunkSize,
  };

  root.updateMatrixWorld(true);

  /** 先扫一遍：哪些批可合并、按"材质签名 + 块"分桶，并统计每桶的顶点数。 */
  const groups = new Map<string, Group>();
  /** 批 → 它的几何/签名信息，扫第二遍时复用，避免重复算。 */
  const batchInfo = new Map<THREE.InstancedMesh, { signature: string; vertices: number; indices: number }>();
  const matrix = new THREE.Matrix4();
  const translation = new THREE.Vector3();

  root.traverse((object) => {
    const batch = object as THREE.InstancedMesh;
    if (!batch.isInstancedMesh) return;
    if (batch.count < 2) return;
    if (batch.visible === false) return;
    if (batch.userData?.mergeable === false) return;
    const material = batch.material;
    if (!material || Array.isArray(material)) return;
    // 能力位：带策略的读 batchable，旧材质回落 `!transparent`。
    if (!renderPolicyOf(material as THREE.Material).batchable) return;
    if (!bakeable(batch.geometry)) return;
    // 逐实例颜色烘不出来：`instanceColor` 由着色器里的 `USE_INSTANCING_COLOR` 乘进底色，
    // 合并成一个 Mesh 之后这条路径消失，实例会集体退回母材质的白底（实测：植被从绿色变纯白）。
    // 要么改材质走顶点色，要么不合并——现阶段选后者，代价是这类批次保留原样。
    if (batch.instanceColor) return;

    const position = batch.geometry.attributes.position;
    const index = batch.geometry.index;
    const perInstanceVerts = position.count;
    const perInstanceIndices = index ? index.count : position.count;
    const signature = attributeSignature(batch.geometry);
    batchInfo.set(batch, {
      signature,
      vertices: perInstanceVerts,
      indices: perInstanceIndices,
    });

    for (let instance = 0; instance < batch.count; instance += 1) {
      // 块按**实例落点**算，不按批次落点：资产批次是"整图同类部件一批"，落点都在原点，
      // 按批次分块等于没分块。
      let chunkKey = "-";
      if (chunkSize > 0) {
        batch.getMatrixAt(instance, matrix);
        translation.setFromMatrixPosition(matrix);
        chunkKey = `${Math.floor(translation.x / chunkSize)},${Math.floor(translation.z / chunkSize)}`;
      }
      const key = [
        (material as THREE.Material).uuid,
        signature,
        batch.castShadow ? "c" : "-",
        batch.receiveShadow ? "r" : "-",
        String(batch.layers.mask),
        chunkKey,
      ].join("|");

      let group = groups.get(key);
      if (!group) {
        group = {
          material: material as THREE.Material,
          castShadow: batch.castShadow,
          receiveShadow: batch.receiveShadow,
          layerMask: batch.layers.mask,
          entries: [],
          vertices: 0,
          indices: 0,
          chunkKey,
        };
        groups.set(key, group);
      }
      group.entries.push({ batch, instance });
      group.vertices += perInstanceVerts;
      group.indices += perInstanceIndices;
    }
  });

  if (groups.size === 0) return empty;

  const stats: MergeStats = { ...empty, groups: groups.size };
  let budgetUsed = 0;
  /** 被吃掉的批次 → 还剩多少实例没被吃掉（部分合并时批次要继续留着）。 */
  const consumed = new Map<THREE.InstancedMesh, Set<number>>();

  for (const group of groups.values()) {
    // 单个实例成组没有意义：它本来就是一次提交，烘一遍只是多花显存。
    if (group.entries.length < 2) continue;
    if (group.vertices > maxVertices || budgetUsed + group.vertices > maxTotalVertices) {
      stats.skippedGroups += 1;
      stats.skippedBatches += new Set(group.entries.map((entry) => entry.batch)).size;
      continue;
    }
    const name = `merge:${group.material.name || group.material.type}:${group.chunkKey}`;
    const mesh = bakeGroup(group, name);
    root.add(mesh);
    freezeStatic(mesh);
    for (const entry of group.entries) {
      let set = consumed.get(entry.batch);
      if (!set) {
        set = new Set();
        consumed.set(entry.batch, set);
      }
      set.add(entry.instance);
    }
    budgetUsed += group.vertices;
    stats.meshes += 1;
    stats.vertices += group.vertices;
  }

  /**
   * 收拾原批次：整批都被吃掉的直接摘掉；只被吃掉一部分的（同批实例散在多个块里）必须重建
   * 剩余实例，否则那些实例会连同批次一起消失——这是"合并后少东西"最容易出的现场。
   */
  stats.batches = consumed.size;
  for (const [batch, taken] of consumed) {
    if (taken.size >= batch.count) {
      batch.removeFromParent();
      continue;
    }
    const kept: THREE.Matrix4[] = [];
    const next = new THREE.Matrix4();
    for (let i = 0; i < batch.count; i += 1) {
      if (taken.has(i)) continue;
      batch.getMatrixAt(i, next);
      kept.push(next.clone());
    }
    for (let i = 0; i < kept.length; i += 1) batch.setMatrixAt(i, kept[i]);
    batch.count = kept.length;
    batch.instanceMatrix.needsUpdate = true;
    batch.computeBoundingSphere();
  }

  return stats;
}
import * as THREE from "three";
import { tintFreeSignature } from "./materialCanon.js";
import { renderPolicyOf } from "./materialBuilder.js";
import { tagChunkExtent } from "./compact.js";
import { freezeStatic, isStaticFrozen, thawStatic } from "./staticFreeze.js";

/**
 * 运行时静态实例合批器（引擎借鉴 04 · 切片 0 框架侧）。
 *
 * 交付形态：模型运行时出现/消失时，**只动受影响的桶**，不重烘整张图。
 * - 桶键 = 几何 uuid + 材质键（或 `tintFreeSignature`）+ 空间格 + 层掩码；
 * - 加实例优先写 InstancedMesh 的空余容量（每桶按 `growthHeadroom` 预留）；
 *   满容只扩这一个桶（复制旧实例矩阵到更大容量的新节点，旧节点释放），其余桶对象引用不变；
 * - 删实例用「末槽换位」保持实例稠密：只改一个矩阵会同步更新被换位实例的归属记录；
 * - 每次增删只重算受影响桶的 `boundingSphere` 并刷新 `chunkCenter/chunkRadius/chunkKey`；
 * - 桶节点遵守冻结契约：写入前 `thawStatic`，写后 `freezeStatic`。
 *
 * 这里不直接持有 `ChunkCuller`：返回值携带 `createdBuckets / repackedBuckets / touchedBuckets`
 * 与节点引用，由上层按 event 驱动 `culler.add / updateExtent / remove`，保持两层解耦。
 */

export interface IncrementalBatchOptions {
  /** 空间分块边长（米）；0/缺省 = 不分块。 */
  readonly chunkSize?: number;
  /** 每桶预留的空余槽位比例（至少 1 个）；默认 0.25。 */
  readonly growthHeadroom?: number;
  /** 只有色调不同的材质并进同桶（同 compact.splitTint）；默认关闭。 */
  readonly splitTint?: boolean;
  /** 桶键前缀，写入 `chunkKey`；默认 `rt`，避免与整图压实 `batch:` 冲突。 */
  readonly keyPrefix?: string;
}

export interface IncrementalSlotRef {
  readonly bucketKey: string;
  readonly slot: number;
}

export interface IncrementalAddResult {
  readonly id: string;
  /** 是否至少有一个部件进了实例桶；false 表示模型没有可合批网格。 */
  readonly instantiated: boolean;
  /** 因 InstancedMesh / SkinnedMesh / 非可合批策略 / 不可见 / 无材质被跳过的部件数。 */
  readonly skippedParts: number;
  /** 本次新增的桶键。 */
  readonly createdBuckets: readonly string[];
  /** 因满容而局部扩容重建的既有桶键（只有这些桶节点引用变化）。 */
  readonly repackedBuckets: readonly string[];
  /** 写入了新实例的既有/新建桶键（含未扩容的）。 */
  readonly touchedBuckets: readonly string[];
  readonly addedSlots: readonly IncrementalSlotRef[];
  /** 受影响桶的节点引用（上层据此登记 ChunkCuller/阴影候选）。 */
  readonly nodes: readonly THREE.InstancedMesh[];
}

export interface IncrementalRemoveResult {
  readonly id: string;
  readonly instantiated: boolean;
  readonly removedSlots: readonly IncrementalSlotRef[];
  /** 实例清空后被摘除并释放的桶键。 */
  readonly removedBuckets: readonly string[];
  /** 仍有实例但实例矩阵/包围球变化的既有桶键。 */
  readonly touchedBuckets: readonly string[];
  readonly nodes: readonly THREE.InstancedMesh[];
}

export interface IncrementalBatchStats {
  readonly buckets: number;
  readonly instances: number;
  readonly capacity: number;
  readonly models: number;
  /** 当前处于冻结态的桶节点数（应等于非空 buckets）。 */
  readonly frozenBuckets: number;
}

interface BucketState {
  readonly key: string;
  readonly geometry: THREE.BufferGeometry;
  readonly baseMaterial: THREE.Material;
  material: THREE.Material;
  readonly cell: string;
  readonly layerMask: number;
  node: THREE.InstancedMesh;
  count: number;
  capacity: number;
  ids: string[];
  /** splitTint 逐槽色值；未启用或未出现多色时为 undefined。 */
  colors?: THREE.Color[];
  /** 是否已切到「母材质置白 + instanceColor」模式。 */
  usesInstanceColor: boolean;
}

interface PartInfo {
  readonly geometry: THREE.BufferGeometry;
  readonly material: THREE.Material;
  readonly matrixWorld: THREE.Matrix4;
  readonly layerMask: number;
}

const _tmpMatrix = new THREE.Matrix4();
const _tmpColor = new THREE.Color();

export class IncrementalAssetBatcher {
  private readonly buckets = new Map<string, BucketState>();
  /** 模型 id → (桶键 → 槽位)，删除时 O(部件数) 定位。 */
  private readonly records = new Map<string, Map<string, number>>();
  private readonly chunkSize: number;
  private readonly growthHeadroom: number;
  private readonly splitTint: boolean;
  private readonly keyPrefix: string;
  private bucketSeq = 0;
  private totalInstances = 0;

  constructor(
    private readonly root: THREE.Object3D,
    options: IncrementalBatchOptions = {},
  ) {
    this.chunkSize = Math.max(0, options.chunkSize ?? 0);
    this.growthHeadroom = Math.max(0, options.growthHeadroom ?? 0.25);
    this.splitTint = options.splitTint === true;
    this.keyPrefix = options.keyPrefix ?? "rt";
  }

  /** 运行时接入一个模型（组或单 Mesh）。重复 id 直接抛错，避免静默覆盖旧实例。 */
  add(id: string, object: THREE.Object3D): IncrementalAddResult {
    if (this.records.has(id)) throw new Error(`IncrementalAssetBatcher: 模型 "${id}" 已存在`);
    this.root.updateMatrixWorld(true);
    object.updateMatrixWorld(true);
    const rootInverse = new THREE.Matrix4().copy(this.root.matrixWorld).invert();

    const grouped = new Map<string, { bucket?: BucketState; cell: string; parts: PartInfo[] }>();
    let skippedParts = 0;
    object.traverse((child) => {
      if (!(child as THREE.Mesh).isMesh) return;
      const mesh = child as THREE.Mesh;
      if ((mesh as THREE.InstancedMesh).isInstancedMesh || (mesh as THREE.SkinnedMesh).isSkinnedMesh) {
        skippedParts += 1;
        return;
      }
      if (!mesh.geometry || !mesh.material || Array.isArray(mesh.material) || mesh.visible === false) {
        skippedParts += 1;
        return;
      }
      const material = mesh.material as THREE.Material;
      if (!renderPolicyOf(material).batchable) {
        skippedParts += 1;
        return;
      }
      _tmpMatrix.multiplyMatrices(rootInverse, mesh.matrixWorld);
      const matrixWorld = _tmpMatrix.clone();
      const materialKey = this.splitTint ? tintFreeSignature(material) : material.uuid;
      let cell = "";
      if (this.chunkSize > 0) {
        const cellX = Math.floor(matrixWorld.elements[12] / this.chunkSize);
        const cellZ = Math.floor(matrixWorld.elements[14] / this.chunkSize);
        cell = `c${cellX},${cellZ}`;
      }
      const geometry = mesh.geometry as THREE.BufferGeometry;
      const layerMask = mesh.layers.mask;
      const key = `${geometry.uuid}|${materialKey}|${cell}|${layerMask}`;
      let group = grouped.get(key);
      if (!group) {
        group = { bucket: this.buckets.get(key), cell, parts: [] };
        grouped.set(key, group);
      }
      group.parts.push({ geometry, material, matrixWorld, layerMask });
    });

    const createdBuckets: string[] = [];
    const repackedBuckets: string[] = [];
    const touchedBuckets: string[] = [];
    const addedSlots: IncrementalSlotRef[] = [];
    const touchedNodes = new Map<string, THREE.InstancedMesh>();
    const record = new Map<string, number>();

    for (const [key, group] of grouped) {
      const parts = group.parts;
      if (parts.length === 0) continue;
      let bucket = group.bucket;
      const isNew = !bucket;
      if (!bucket) {
        bucket = this.createBucket(key, parts[0]!, group.cell, parts.length, parts);
        this.buckets.set(key, bucket);
        createdBuckets.push(bucket.key);
      } else if (bucket.count + parts.length > bucket.capacity) {
        this.growBucket(bucket, bucket.count + parts.length);
        repackedBuckets.push(bucket.key);
      }
      const startSlot = bucket.count;
      if (!isNew) thawStatic(bucket.node);
      for (let i = 0; i < parts.length; i += 1) {
        const slot = startSlot + i;
        const part = parts[i]!;
        bucket.node.setMatrixAt(slot, part.matrixWorld);
        bucket.ids.push(id);
        record.set(key, slot);
        addedSlots.push({ bucketKey: bucket.key, slot });
      }
      bucket.count += parts.length;
      this.writeColorsForNewParts(bucket, parts, startSlot);
      this.finishBucketUpdate(bucket);
      touchedBuckets.push(bucket.key);
      touchedNodes.set(bucket.key, bucket.node);
      if (!isNew) freezeStatic(bucket.node);
    }

    if (record.size > 0) this.records.set(id, record);
    this.totalInstances += addedSlots.length;
    return {
      id,
      instantiated: addedSlots.length > 0,
      skippedParts,
      createdBuckets,
      repackedBuckets,
      touchedBuckets,
      addedSlots,
      nodes: [...touchedNodes.values()],
    };
  }

  /** 移除模型：末槽换位删除，只重算受影响桶；空桶摘除并释放。未知 id 明确抛错。 */
  remove(id: string): IncrementalRemoveResult {
    const record = this.records.get(id);
    if (!record) throw new Error(`IncrementalAssetBatcher: 模型 "${id}" 不存在`);
    const byBucket = new Map<string, number[]>();
    for (const [bucketKey, slot] of record) {
      const list = byBucket.get(bucketKey) ?? [];
      list.push(slot);
      byBucket.set(bucketKey, list);
    }

    const removedSlots: IncrementalSlotRef[] = [];
    const removedBuckets: string[] = [];
    const touchedBuckets: string[] = [];
    const touchedNodes = new Map<string, THREE.InstancedMesh>();

    for (const [bucketKey, slots] of byBucket) {
      const bucket = this.buckets.get(bucketKey);
      if (!bucket) continue;
      thawStatic(bucket.node);
      // 降序换位：先删高槽，避免低槽换位把待删槽位冲掉。
      slots.sort((a, b) => b - a);
      for (const slot of slots) {
        const last = bucket.count - 1;
        if (slot !== last) {
          bucket.node.getMatrixAt(last, _tmpMatrix);
          bucket.node.setMatrixAt(slot, _tmpMatrix);
          if (bucket.usesInstanceColor) {
            bucket.node.getColorAt(last, _tmpColor);
            bucket.node.setColorAt(slot, _tmpColor);
          }
          const movedId = bucket.ids[last]!;
          bucket.ids[slot] = movedId;
          const movedRecord = this.records.get(movedId);
          if (movedRecord) movedRecord.set(bucketKey, slot);
        }
        bucket.ids.pop();
        bucket.count -= 1;
        removedSlots.push({ bucketKey: bucket.key, slot });
      }
      this.totalInstances -= slots.length;
      if (bucket.count === 0) {
        bucket.node.removeFromParent();
        bucket.node.dispose();
        this.buckets.delete(bucketKey);
        removedBuckets.push(bucket.key);
      } else {
        this.finishBucketUpdate(bucket);
        freezeStatic(bucket.node);
        touchedBuckets.push(bucket.key);
        touchedNodes.set(bucket.key, bucket.node);
      }
    }

    this.records.delete(id);
    return {
      id,
      instantiated: removedSlots.length > 0,
      removedSlots,
      removedBuckets,
      touchedBuckets,
      nodes: [...touchedNodes.values()],
    };
  }

  /** 某模型是否在管理内。 */
  has(id: string): boolean {
    return this.records.has(id);
  }

  /** 某模型的部件槽位（诊断/测试用，返回副本；bucketKey 为 chunkKey）。 */
  slotsOf(id: string): readonly IncrementalSlotRef[] {
    const record = this.records.get(id);
    if (!record) return [];
    return [...record].map(([bucketKey, slot]) => ({
      bucketKey: this.buckets.get(bucketKey)?.key ?? bucketKey,
      slot,
    }));
  }

  /** 某桶当前节点（按 chunkKey 查；诊断/测试用）。 */
  nodeOf(bucketKey: string): THREE.InstancedMesh | undefined {
    for (const bucket of this.buckets.values()) {
      if (bucket.key === bucketKey) return bucket.node;
    }
    return undefined;
  }

  stats(): IncrementalBatchStats {
    let capacity = 0;
    let frozenBuckets = 0;
    for (const bucket of this.buckets.values()) {
      capacity += bucket.capacity;
      if (isStaticFrozen(bucket.node)) frozenBuckets += 1;
    }
    return {
      buckets: this.buckets.size,
      instances: this.totalInstances,
      capacity,
      models: this.records.size,
      frozenBuckets,
    };
  }

  /** 释放全部桶节点（实例缓冲）；不删除 root 上其他对象。 */
  dispose(): void {
    for (const bucket of this.buckets.values()) {
      bucket.node.removeFromParent();
      thawStatic(bucket.node);
      bucket.node.dispose();
    }
    this.buckets.clear();
    this.records.clear();
    this.totalInstances = 0;
  }

  private createBucket(
    key: string,
    first: PartInfo,
    cell: string,
    initialCount: number,
    parts: readonly PartInfo[],
  ): BucketState {
    const material = first.material;
    const capacity = initialCount + this.headroomFor(initialCount);
    const node = new THREE.InstancedMesh(first.geometry, material, capacity);
    node.name = `batch:${material.name || material.type}`;
    const policy = renderPolicyOf(material);
    node.castShadow = policy.castShadow;
    node.receiveShadow = policy.receiveShadow;
    node.renderOrder = policy.renderOrder;
    node.layers.mask = first.layerMask;
    node.instanceMatrix.setUsage(THREE.DynamicDrawUsage);
    node.count = initialCount;
    this.bucketSeq += 1;
    const label = material.name || material.type;
    const bucketKey = `${this.keyPrefix}:${label}:${cell || "-"}#${this.bucketSeq}`;
    tagChunkExtent(node, bucketKey);
    this.root.add(node);
    freezeStatic(node);
    const bucket: BucketState = {
      key: bucketKey,
      geometry: first.geometry,
      baseMaterial: material,
      material,
      cell,
      layerMask: first.layerMask,
      node,
      count: 0,
      capacity,
      ids: [],
      usesInstanceColor: false,
      colors: this.splitTint ? new Array<THREE.Color>(capacity) : undefined,
    };
    return bucket;
  }

  /** 桶满：只重建这一个桶，复制旧实例矩阵/颜色到更大容量的新节点。 */
  private growBucket(bucket: BucketState, needed: number): void {
    const newCapacity = needed + this.headroomFor(needed);
    const oldNode = bucket.node;
    thawStatic(oldNode);
    const next = new THREE.InstancedMesh(bucket.geometry, bucket.material, newCapacity);
    next.name = oldNode.name;
    next.castShadow = oldNode.castShadow;
    next.receiveShadow = oldNode.receiveShadow;
    next.renderOrder = oldNode.renderOrder;
    next.layers.mask = oldNode.layers.mask;
    next.frustumCulled = true;
    next.instanceMatrix.setUsage(THREE.DynamicDrawUsage);
    next.count = bucket.count;
    for (let i = 0; i < bucket.count; i += 1) {
      oldNode.getMatrixAt(i, _tmpMatrix);
      next.setMatrixAt(i, _tmpMatrix);
    }
    if (bucket.usesInstanceColor && bucket.colors) {
      for (let i = 0; i < bucket.count; i += 1) {
        next.setColorAt(i, bucket.colors[i]!);
      }
      if (next.instanceColor) next.instanceColor.needsUpdate = true;
    }
    oldNode.removeFromParent();
    oldNode.dispose();
    this.root.add(next);
    bucket.node = next;
    bucket.capacity = newCapacity;
    tagChunkExtent(next, bucket.key);
    // 调用方负责紧接着写入新实例并冻结；这里先不冻结，保持与「新桶」路径一致。
  }

  private writeColorsForNewParts(bucket: BucketState, parts: readonly PartInfo[], startSlot: number): void {
    if (!this.splitTint || !bucket.colors) return;
    for (let i = 0; i < parts.length; i += 1) {
      const tint = (parts[i]!.material as { color?: THREE.Color }).color;
      const color = tint ? tint.clone() : new THREE.Color(1, 1, 1);
      bucket.colors[startSlot + i] = color;
    }
    if (!bucket.usesInstanceColor) {
      // 只有出现第二种色调才需要切到白色母材质 + instanceColor；单色保持逐位一致。
      const first = bucket.colors[0];
      const varied = bucket.colors.some((color) => !color.equals(first));
      if (!varied) return;
      const cloned = bucket.baseMaterial.clone();
      const baseColor = (cloned as { color?: THREE.Color }).color;
      baseColor?.setRGB(1, 1, 1);
      bucket.material = cloned;
      bucket.node.material = cloned;
      bucket.usesInstanceColor = true;
      for (let i = 0; i < bucket.count; i += 1) {
        bucket.node.setColorAt(i, bucket.colors[i] ?? _tmpColor.setRGB(1, 1, 1));
      }
    } else {
      for (let i = 0; i < parts.length; i += 1) {
        bucket.node.setColorAt(startSlot + i, bucket.colors[startSlot + i]!);
      }
    }
    if (bucket.node.instanceColor) bucket.node.instanceColor.needsUpdate = true;
  }

  private finishBucketUpdate(bucket: BucketState): void {
    bucket.node.count = bucket.count;
    bucket.node.instanceMatrix.needsUpdate = true;
    if (bucket.node.instanceColor) bucket.node.instanceColor.needsUpdate = true;
    bucket.node.computeBoundingSphere();
    tagChunkExtent(bucket.node, bucket.key);
  }

  private headroomFor(count: number): number {
    return Math.max(1, Math.ceil(count * this.growthHeadroom));
  }
}
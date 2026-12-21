import type * as THREE from "three";

/**
 * BatchedMesh 替换评估（引擎借鉴 04 · 切片 3）。
 *
 * three 的 `InstancedMesh` 只适合「同一几何 × 多份实例」；当同一材质下有很多不同几何
 * （同材质多形状）时，实例桶会被几何数量打散成大量 draw call。`BatchedMesh` 能把
 * 同材质多几何收进一个提交，但每几何有额外容量/索引管理成本，**不为了换而换**。
 *
 * 判据（文档口径）：按材质聚合，统计「同材质拥有 >1 种几何」的批次占比；
 * 批次占比 ≥ `threshold`（默认 30%）才推荐另开替换切片。本函数只读不建任何对象。
 */
export interface BatchedMeshAuditOptions {
  /** 同材质多形状批次占比阈值，默认 0.3。 */
  readonly threshold?: number;
}

export interface BatchedMeshMaterialBreakdown {
  readonly materialUuid: string;
  readonly materialName: string;
  readonly geometries: number;
  readonly batches: number;
  readonly instances: number;
}

export interface BatchedMeshAudit {
  readonly totalBatches: number;
  readonly totalInstances: number;
  readonly materials: number;
  /** 同材质拥有 >1 种几何的材质数。 */
  readonly multiGeometryMaterials: number;
  /** 这些材质下的批次数 / 总批次数（0..1）。 */
  readonly multiGeometryDrawShare: number;
  /** 这些材质下的实例数 / 总实例数（0..1）。 */
  readonly multiGeometryInstanceShare: number;
  /** 若换 BatchedMesh，多形状材质可省的 draw call 估算（批次数 - 材质数）。 */
  readonly estimatedDrawSavings: number;
  readonly threshold: number;
  readonly recommended: boolean;
  readonly reason: string;
  /** 前若干个同材质多形状分组（诊断展示用）。 */
  readonly top: readonly BatchedMeshMaterialBreakdown[];
}

const MAX_TOP_GROUPS = 8;

/** 统计 root 下可绘制批次的「同材质多形状」占比，返回是否值得换 BatchedMesh。 */
export function auditBatchedMeshAdoption(
  root: THREE.Object3D,
  options: BatchedMeshAuditOptions = {},
): BatchedMeshAudit {
  const threshold = options.threshold ?? 0.3;
  const byMaterial = new Map<
    string,
    { name: string; geometries: Set<string>; batches: number; instances: number }
  >();

  root.traverse((object) => {
    if (object.visible === false) return;
    const mesh = object as THREE.Mesh;
    if (!mesh.isMesh) return;
    if (!mesh.geometry) return;
    const material = mesh.material as THREE.Material | THREE.Material[] | undefined;
    if (!material || Array.isArray(material)) return;
    const instanced = object as THREE.InstancedMesh;
    const isInstanced = instanced.isInstancedMesh === true;
    if (isInstanced && instanced.count <= 0) return;
    const uuid = material.uuid;
    let entry = byMaterial.get(uuid);
    if (!entry) {
      entry = {
        name: material.name || material.type,
        geometries: new Set<string>(),
        batches: 0,
        instances: 0,
      };
      byMaterial.set(uuid, entry);
    }
    entry.geometries.add(mesh.geometry.uuid);
    entry.batches += 1;
    entry.instances += isInstanced ? instanced.count : 1;
  });

  let totalBatches = 0;
  let totalInstances = 0;
  let multiGeometryMaterials = 0;
  let multiBatches = 0;
  let multiInstances = 0;
  let estimatedDrawSavings = 0;
  const breakdowns: BatchedMeshMaterialBreakdown[] = [];

  for (const [uuid, entry] of byMaterial) {
    totalBatches += entry.batches;
    totalInstances += entry.instances;
    const breakdown: BatchedMeshMaterialBreakdown = {
      materialUuid: uuid,
      materialName: entry.name,
      geometries: entry.geometries.size,
      batches: entry.batches,
      instances: entry.instances,
    };
    breakdowns.push(breakdown);
    if (entry.geometries.size > 1) {
      multiGeometryMaterials += 1;
      multiBatches += entry.batches;
      multiInstances += entry.instances;
      estimatedDrawSavings += Math.max(0, entry.batches - 1);
    }
  }

  const multiGeometryDrawShare = totalBatches > 0 ? multiBatches / totalBatches : 0;
  const multiGeometryInstanceShare = totalInstances > 0 ? multiInstances / totalInstances : 0;
  const recommended = totalBatches > 0 && multiGeometryDrawShare >= threshold;
  const percent = (value: number): string => `${(value * 100).toFixed(1)}%`;
  let reason: string;
  if (totalBatches === 0) {
    reason = "场景没有可评估的静态批次";
  } else if (recommended) {
    reason = `同材质多形状占批次 ${percent(multiGeometryDrawShare)} ≥ ${percent(threshold)}，` +
      `可用 BatchedMesh 合并 ${multiGeometryMaterials} 组材质、约省 ${estimatedDrawSavings} 个 draw`;
  } else {
    reason = `同材质多形状仅占批次 ${percent(multiGeometryDrawShare)} < ${percent(threshold)}，保持 InstancedMesh`;
  }

  breakdowns.sort((a, b) => b.batches - a.batches || b.geometries - a.geometries);
  const top = breakdowns.filter((item) => item.geometries > 1).slice(0, MAX_TOP_GROUPS);

  return {
    totalBatches,
    totalInstances,
    materials: byMaterial.size,
    multiGeometryMaterials,
    multiGeometryDrawShare,
    multiGeometryInstanceShare,
    estimatedDrawSavings,
    threshold,
    recommended,
    reason,
    top: Object.freeze(top),
  };
}
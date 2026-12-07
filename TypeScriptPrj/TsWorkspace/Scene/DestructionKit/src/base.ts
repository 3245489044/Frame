import { of, VOXEL_AIR_NODE, type VoxelValue } from 'engine-core-ts';
import { vec3, type AabbM, type BaseSampler, type BoxShape, type TileDesc, type Vec3 } from './types.js';

const AIR = of(VOXEL_AIR_NODE);

/** 盒体（含分层）在局部米坐标下的材质判定。盒体并集，命中后立即返回。 */
export function nodeAt(shape: BoxShape, local: Vec3): number {
  for (const part of shape.parts) {
    if (
      local.x < part.min.x ||
      local.x >= part.max.x ||
      local.y < part.min.y ||
      local.y >= part.max.y ||
      local.z < part.min.z ||
      local.z >= part.max.z
    ) {
      continue;
    }
    const layers = part.layers;
    if (layers && layers.length > 0) {
      const depth = part.max.y - local.y;
      for (const layer of layers) {
        if (depth <= layer.depthM) return layer.node;
      }
    }
    return part.node;
  }
  return VOXEL_AIR_NODE;
}

/**
 * 由盒体描述构造解析基底：格 (i,j,k) 的中心点 = origin + (下标 + 0.5) * cellM。
 * 基底只回答「没有编辑时的真值」，任何时候都不分配整块数组。
 */
export function boxBase(shape: BoxShape, cellM: number, originM: Vec3): BaseSampler {
  return {
    sample(i: number, j: number, k: number): VoxelValue {
      const node = nodeAt(
        shape,
        vec3(originM.x + (i + 0.5) * cellM, originM.y + (j + 0.5) * cellM, originM.z + (k + 0.5) * cellM),
      );
      return node === VOXEL_AIR_NODE ? AIR : of(node);
    },
  };
}

/** 盒体并集的局部包围盒。 */
export function shapeBounds(shape: BoxShape): AabbM {
  let minX = Infinity;
  let minY = Infinity;
  let minZ = Infinity;
  let maxX = -Infinity;
  let maxY = -Infinity;
  let maxZ = -Infinity;
  for (const part of shape.parts) {
    minX = Math.min(minX, part.min.x);
    minY = Math.min(minY, part.min.y);
    minZ = Math.min(minZ, part.min.z);
    maxX = Math.max(maxX, part.max.x);
    maxY = Math.max(maxY, part.max.y);
    maxZ = Math.max(maxZ, part.max.z);
  }
  if (!Number.isFinite(minX)) {
    return { min: vec3(0, 0, 0), max: vec3(0, 0, 0) };
  }
  return { min: vec3(minX, minY, minZ), max: vec3(maxX, maxY, maxZ) };
}

/** 米制长度换算格数：接近整数按整数取，避免 1.0000000001 被 ceil 成 2。 */
function cellsFor(extent: number, cellM: number): number {
  const n = extent / cellM;
  const rounded = Math.round(n);
  if (Math.abs(n - rounded) < 1e-6) return Math.max(1, rounded);
  return Math.max(1, Math.ceil(n));
}

/** 用盒体描述生成一块可直接挂到目标上的叶。 */
export function boxTileFromShape(id: string, shape: BoxShape, cellM: number, originM?: Vec3): TileDesc {
  const bounds = shapeBounds(shape);
  const origin = originM ?? bounds.min;
  const sx = cellsFor(bounds.max.x - origin.x, cellM);
  const sy = cellsFor(bounds.max.y - origin.y, cellM);
  const sz = cellsFor(bounds.max.z - origin.z, cellM);
  return {
    id,
    size: [sx, sy, sz],
    originM: origin,
    base: boxBase(shape, cellM, origin),
  };
}

/** 遍历盒体包围盒内的所有格，统计实占格数（仅用于挂载前预算判断，不常驻）。 */
export function countSolidCells(shape: BoxShape, cellM: number): number {
  const bounds = shapeBounds(shape);
  const nx = cellsFor(bounds.max.x - bounds.min.x, cellM);
  const ny = cellsFor(bounds.max.y - bounds.min.y, cellM);
  const nz = cellsFor(bounds.max.z - bounds.min.z, cellM);
  let count = 0;
  for (let i = 0; i < nx; i++) {
    for (let j = 0; j < ny; j++) {
      for (let k = 0; k < nz; k++) {
        const p = vec3(
          bounds.min.x + (i + 0.5) * cellM,
          bounds.min.y + (j + 0.5) * cellM,
          bounds.min.z + (k + 0.5) * cellM,
        );
        if (nodeAt(shape, p) !== VOXEL_AIR_NODE) count++;
      }
    }
  }
  return count;
}

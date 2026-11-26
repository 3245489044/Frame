/**
 * C# `Card.Voxel.VoxelValue` 的 TS 对等实现。
 * 存储语义：两个节点 + 8 位混合权重；`blend < 128` 时主节点为 nodeA。
 */
import type { VoxelValue } from './contract.generated.js';
import { VOXEL_AIR_NODE } from './contract.generated.js';
import { clampByte, f32, f32Add, f32Clamp01, f32Div, f32Mul, f32Sub, truncToInt } from './float.js';
import { VoxelSuperposition } from './voxel-superposition.js';

export const AIR_NODE = VOXEL_AIR_NODE;

export const AIR: VoxelValue = { nodeA: AIR_NODE, nodeB: AIR_NODE, blend: 0 };

export function of(node: number): VoxelValue {
  return { nodeA: node, nodeB: node, blend: 0 };
}

export function primary(value: VoxelValue): number {
  return value.blend < 128 ? value.nodeA : value.nodeB;
}

export function isAir(value: VoxelValue): boolean {
  return value.nodeA === AIR_NODE && value.nodeB === AIR_NODE;
}

/** 混合权重（0..1，主节点侧 ≥ 0.5）。 */
export function blendWeight(value: VoxelValue): number {
  return f32Div(value.blend, 255);
}

export function equals(a: VoxelValue, b: VoxelValue): boolean {
  return a.nodeA === b.nodeA && a.nodeB === b.nodeB && a.blend === b.blend;
}

/**
 * 把 `to` 以权重 `t` 混入 `from`。
 * 纯节点走快路径（与 C# 逐字节一致）；任一侧是混合时经叠加态编码。
 */
export function blendTo(from: VoxelValue, to: VoxelValue, t: number): VoxelValue {
  t = f32Clamp01(f32(t));
  if (t <= 0) return from;
  if (t >= 1) return to;

  const fromPure = from.blend === 0 || from.nodeA === from.nodeB;
  const toPure = to.blend === 0 || to.nodeA === to.nodeB;
  if (fromPure && toPure) {
    const blend = clampByte(truncToInt(f32Add(f32Mul(t, 255), 0.5)));
    return { nodeA: from.nodeA, nodeB: to.nodeA, blend };
  }

  const superposition = VoxelSuperposition.from(from);
  superposition.mixIn(to, t);
  return superposition.toValue();
}

/**
 * C# `Card.Voxel.VoxelSuperposition` 的 TS 对等实现：
 * 同格多写按节点累加权重（加法可交换），提交时取权重最大的两个节点编码。
 */
import { clampByte, f32, f32Add, f32Clamp01, f32Div, f32Mul, f32Sub, truncToInt } from './float.js';
import type { VoxelValue } from './contract.generated.js';

const AIR_VALUE: VoxelValue = { nodeA: 0, nodeB: 0, blend: 0 };

interface Entry {
  node: number;
  weight: number;
}

export class VoxelSuperposition {
  private entries: Entry[] = [];
  private pinned: VoxelValue | null = null;
  private total = 0;

  static from(value: VoxelValue): VoxelSuperposition {
    const superposition = new VoxelSuperposition();
    superposition.pin(value);
    return superposition;
  }

  /** 原样钉住单值：编码时逐字节返回，不做权重往返。 */
  pin(value: VoxelValue): void {
    this.pinned = value;
    this.entries = [];
    this.total = 0;
  }

  get count(): number {
    return this.pinned !== null ? 1 : this.entries.length;
  }

  get totalWeight(): number {
    return this.pinned !== null ? 1 : this.total;
  }

  mixIn(value: VoxelValue, weight: number): void {
    weight = f32Clamp01(f32(weight));
    if (weight <= 0) return;

    this.expandPinned();

    if (weight >= 1) {
      this.entries = [];
      this.total = 0;
      this.addExpanded(value, 1);
      return;
    }

    const keep = f32Sub(1, weight);
    for (const entry of this.entries) entry.weight = f32Mul(entry.weight, keep);
    this.total = f32Mul(this.total, keep);
    this.addExpanded(value, weight);
  }

  toValue(): VoxelValue {
    if (this.pinned !== null) return this.pinned;
    if (this.entries.length === 0 || this.total <= 0) return AIR_VALUE;

    let best = -1;
    for (let i = 0; i < this.entries.length; i++) {
      const weight = this.entries[i]!.weight;
      if (weight <= 0) continue;
      if (best < 0 || precedes(this.entries[i]!, this.entries[best]!)) best = i;
    }
    if (best < 0) return AIR_VALUE;

    let second = -1;
    for (let i = 0; i < this.entries.length; i++) {
      if (i === best) continue;
      const weight = this.entries[i]!.weight;
      if (weight <= 0) continue;
      if (second < 0 || precedes(this.entries[i]!, this.entries[second]!)) second = i;
    }
    if (second < 0) return { nodeA: this.entries[best]!.node, nodeB: this.entries[best]!.node, blend: 0 };

    const wa = this.entries[best]!.weight;
    const wb = this.entries[second]!.weight;
    const sum = f32Add(wa, wb);
    if (sum <= 0) return AIR_VALUE;

    const blend = clampByte(truncToInt(f32Add(f32Mul(f32Div(wb, sum), 255), 0.5)));
    return { nodeA: this.entries[best]!.node, nodeB: this.entries[second]!.node, blend };
  }

  private expandPinned(): void {
    if (this.pinned === null) return;
    const value = this.pinned;
    this.pinned = null;
    this.addExpanded(value, 1);
  }

  private addExpanded(value: VoxelValue, weight: number): void {
    if (weight <= 0) return;

    if (value.blend === 0 || value.nodeA === value.nodeB) {
      this.add(value.nodeA, weight);
      return;
    }

    const wb = f32Div(value.blend, 255);
    this.add(value.nodeA, f32Mul(weight, f32Sub(1, wb)));
    this.add(value.nodeB, f32Mul(weight, wb));
  }

  private add(node: number, weight: number): void {
    if (weight <= 0) return;

    const existing = this.entries.find((entry) => entry.node === node);
    if (existing !== undefined) {
      existing.weight = f32Add(existing.weight, weight);
      this.total = f32Add(this.total, weight);
      return;
    }

    this.entries.push({ node, weight });
    this.total = f32Add(this.total, weight);
  }
}

function precedes(candidate: Entry, incumbent: Entry): boolean {
  if (candidate.weight !== incumbent.weight) return candidate.weight > incumbent.weight;
  return candidate.node < incumbent.node;
}

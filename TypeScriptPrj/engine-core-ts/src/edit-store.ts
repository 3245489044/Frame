/**
 * 稀疏编辑存储：C# `GridEditStore<Coord3>` / `VoxelEditStore` 的 TS 对等实现。
 * 按分块分组、块内按扁平局部索引保存覆盖；air 覆盖同样保存（表示“挖掉基底”）。
 */
import { chunkKeyId, chunkOf, localAxes, localIndex, type Coord3 } from './coord3.js';
import type { VoxelValue } from './contract.generated.js';
import { AIR, equals } from './voxel-value.js';

export class EditStore {
  private readonly chunks = new Map<string, Map<number, VoxelValue>>();

  /** 覆盖格总数（块内条目数之和）。 */
  totalOverrides = 0;

  /** 编辑结构版本：任一写入/删除自增。 */
  revision = 0;

  constructor(readonly chunkSize: number) {}

  set(cell: Coord3, value: VoxelValue): void {
    const chunk = chunkOf(cell, this.chunkSize);
    const local = localIndex(cell, this.chunkSize);
    const table = this.tableOf(chunk, true)!;

    const existing = table.get(local);
    if (existing !== undefined) {
      if (equals(existing, value)) return;
      table.set(local, value);
      this.revision++;
      return;
    }

    table.set(local, value);
    this.totalOverrides++;
    this.revision++;
  }

  tryGet(cell: Coord3): VoxelValue | undefined {
    const chunk = chunkOf(cell, this.chunkSize);
    const table = this.tableOf(chunk, false);
    if (table === undefined) return undefined;
    return table.get(localIndex(cell, this.chunkSize));
  }

  removeOverride(cell: Coord3): boolean {
    const chunk = chunkOf(cell, this.chunkSize);
    const id = chunkKeyId(chunk);
    const table = this.chunks.get(id);
    if (table === undefined) return false;
    if (!table.delete(localIndex(cell, this.chunkSize))) return false;

    this.totalOverrides--;
    this.revision++;
    if (table.size === 0) this.chunks.delete(id);
    return true;
  }

  /** 读取当前值：无覆盖时返回基底（TS 侧暂以 air 作基底，生成器接入后替换）。 */
  readCell(cell: Coord3): VoxelValue {
    return this.tryGet(cell) ?? AIR;
  }

  clear(): void {
    this.chunks.clear();
    this.totalOverrides = 0;
    this.revision++;
  }

  /**
   * 遍历指定世界格 AABB 内的覆盖。
   * 实现按“已有分块”迭代（O(活跃块)），不随包围盒体积增长——1km 级窗口必须如此。
   */
  forEachOverrideInBox(
    min: Coord3,
    max: Coord3,
    visit: (cell: Coord3, value: VoxelValue) => void,
  ): void {
    const cs = this.chunkSize;
    const lo = {
      x: Math.min(min.x, max.x),
      y: Math.min(min.y, max.y),
      z: Math.min(min.z, max.z),
    };
    const hi = {
      x: Math.max(min.x, max.x),
      y: Math.max(min.y, max.y),
      z: Math.max(min.z, max.z),
    };
    const c0 = chunkOf(lo, cs);
    const c1 = chunkOf(hi, cs);

    for (const [id, table] of this.chunks) {
      const parts = id.split(',');
      const cx = Number(parts[0]);
      const cy = Number(parts[1]);
      const cz = Number(parts[2]);
      if (cx < c0.x || cx > c1.x || cy < c0.y || cy > c1.y || cz < c0.z || cz > c1.z) continue;

      for (const [local, value] of table) {
        const axes = localAxes(local, cs);
        const cell = {
          x: cx * cs + axes.x,
          y: cy * cs + axes.y,
          z: cz * cs + axes.z,
        };
        if (
          cell.x < lo.x || cell.x > hi.x ||
          cell.y < lo.y || cell.y > hi.y ||
          cell.z < lo.z || cell.z > hi.z
        ) {
          continue;
        }
        visit(cell, value);
      }
    }
  }

  forEachOverride(visit: (cell: Coord3, value: VoxelValue) => void): void {
    for (const [id, table] of this.chunks) {
      const parts = id.split(',');
      const cx = Number(parts[0]);
      const cy = Number(parts[1]);
      const cz = Number(parts[2]);
      for (const [local, value] of table) {
        const axes = localAxes(local, this.chunkSize);
        visit(
          {
            x: cx * this.chunkSize + axes.x,
            y: cy * this.chunkSize + axes.y,
            z: cz * this.chunkSize + axes.z,
          },
          value,
        );
      }
    }
  }

  private tableOf(chunk: Coord3, create: boolean): Map<number, VoxelValue> | undefined {
    const id = chunkKeyId(chunk);
    let table = this.chunks.get(id);
    if (table === undefined && create) {
      table = new Map<number, VoxelValue>();
      this.chunks.set(id, table);
    }
    return table;
  }
}

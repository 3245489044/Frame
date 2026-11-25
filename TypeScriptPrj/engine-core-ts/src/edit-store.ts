/**
 * 稀疏编辑存储：C# `GridEditStore<Coord3>` / `VoxelEditStore` 的 TS 对等实现。
 * 按分块分组、块内按扁平局部索引保存覆盖；air 覆盖同样保存（表示“挖掉基底”）。
 */
import { chunkKeyId, chunkOf, localAxes, localIndex, type Coord3 } from './coord3.js';
import { AIR, equals, type VoxelValue } from './voxel-value.js';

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
   * 遍历全部覆盖（世界格坐标 + 值）。
   * 供渲染/对拍等稀疏消费者使用：成本与编辑数成正比，不做窗口体积扫描。
   */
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

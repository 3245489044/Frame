/**
 * Archetype：签名相同的一组实体，内部按 chunk 分片。
 *
 * 与 C# 侧 `ECS.Core.Archetype` 一致：一个 archetype 只认一种签名，
 * 加减组件 = 把实体从旧 archetype 搬到新 archetype（结构变更，O(组件数)）。
 * 这样"查询"退化成"找出匹配的 archetype 列表"，遍历时不需要逐实体判组件。
 */

import type { AnyComponentType } from './component.js';
import { Chunk } from './chunk.js';
import { NULL_ENTITY, type Entity } from './entity.js';
import type { Signature } from './signature.js';

export interface EntityLocation {
  readonly chunk: number;
  readonly row: number;
}

export class Archetype {
  /** 享受内存池待遇的 chunk 列表：空 chunk 不回收，留着给下一批实体复用。 */
  readonly chunks: Chunk[] = [];
  /** 本 archetype 当前实体数。 */
  count = 0;

  constructor(
    readonly signature: Signature,
    readonly types: readonly AnyComponentType[],
  ) {}

  get chunkCount(): number {
    return this.chunks.length;
  }

  get liveChunkCount(): number {
    let live = 0;
    for (const chunk of this.chunks) if (chunk.count > 0) live++;
    return live;
  }

  chunkAt(index: number): Chunk {
    return this.chunks[index];
  }

  /** 追加实体到最后一段未满的 chunk。 */
  addRow(entity: Entity): EntityLocation {
    let chunkIndex = this.chunks.length - 1;
    if (chunkIndex < 0 || this.chunks[chunkIndex].isFull) {
      this.chunks.push(new Chunk(this.types));
      chunkIndex = this.chunks.length - 1;
    }
    const chunk = this.chunks[chunkIndex];
    const row = chunk.addRow(entity);
    this.count++;
    return { chunk: chunkIndex, row };
  }

  /** 删除一行，返回被 swap 上来的实体（用于修正它的索引）。 */
  removeRow(chunkIndex: number, row: number): Entity {
    const chunk = this.chunks[chunkIndex];
    if (!chunk) throw new RangeError(`Archetype chunk 越界: ${chunkIndex}`);
    const moved = chunk.removeRow(row);
    this.count--;
    return moved;
  }

  clear(): void {
    for (const chunk of this.chunks) chunk.clear();
    this.count = 0;
  }

  /** 遍历本 archetype 里所有非空 chunk（顺序 = chunk 创建顺序，确定性）。 */
  forEachLiveChunk(visit: (chunk: Chunk, chunkIndex: number) => void): void {
    for (let i = 0; i < this.chunks.length; i++) {
      const chunk = this.chunks[i];
      if (chunk.count > 0) visit(chunk, i);
    }
  }

  static readonly EMPTY_MOVED = NULL_ENTITY;
}

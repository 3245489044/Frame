/**
 * 脏块/版本追踪：C# `MathematicalAlgorithms.Spatial.ChunkDirtyTracker` 与
 * `GameEditor.VirtualMatrix.Grid.GridDirtyTracker<Coord3>` 的同一语义。
 * 顺序 = 首次触碰撞序；排空清空但不回收版本表。
 */
import { chunkKeyId, chunkOf, type Coord3 } from './coord3.js';

export interface DirtyChunk {
  readonly chunk: Coord3;
  readonly version: number;
}

/** 区域覆盖的分块坐标（X 最快，其次 Y，最后 Z —— 与 C# `GridRegion.Chunks` 一致）。 */
export function* regionChunks(min: Coord3, max: Coord3, chunkSize: number): Generator<Coord3> {
  const lo = chunkOf(
    { x: Math.min(min.x, max.x), y: Math.min(min.y, max.y), z: Math.min(min.z, max.z) },
    chunkSize,
  );
  const hi = chunkOf(
    { x: Math.max(min.x, max.x), y: Math.max(min.y, max.y), z: Math.max(min.z, max.z) },
    chunkSize,
  );

  for (let z = lo.z; z <= hi.z; z++) {
    for (let y = lo.y; y <= hi.y; y++) {
      for (let x = lo.x; x <= hi.x; x++) {
        yield { x, y, z };
      }
    }
  }
}

export class DirtyTracker {
  private readonly versions = new Map<string, number>();
  private readonly keys = new Set<string>();
  private dirty: DirtyChunk[] = [];
  private version = 0;

  get currentVersion(): number {
    return this.version;
  }

  get pendingCount(): number {
    return this.dirty.length;
  }

  /** 分块最后一次写入时的版本；从未写过返回 0。 */
  versionOf(chunk: Coord3): number {
    return this.versions.get(chunkKeyId(chunk)) ?? 0;
  }

  /** 变更前自增版本，返回新版本。 */
  beginChange(): number {
    return ++this.version;
  }

  markRegion(min: Coord3, max: Coord3, chunkSize: number): void {
    for (const chunk of regionChunks(min, max, chunkSize)) this.touch(chunk);
  }

  markCube(center: Coord3, radius: number, chunkSize: number): void {
    this.markRegion(
      { x: center.x - radius, y: center.y - radius, z: center.z - radius },
      { x: center.x + radius, y: center.y + radius, z: center.z + radius },
      chunkSize,
    );
  }

  /** 取走当前脏块快照并清空。 */
  drain(): DirtyChunk[] {
    if (this.dirty.length === 0) return [];
    const drained = this.dirty;
    this.dirty = [];
    this.keys.clear();
    return drained;
  }

  private touch(chunk: Coord3): void {
    const id = chunkKeyId(chunk);
    this.versions.set(id, this.version);
    if (!this.keys.has(id)) {
      this.keys.add(id);
      this.dirty.push({ chunk, version: this.version });
    }
  }
}

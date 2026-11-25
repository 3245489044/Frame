/**
 * 写事务：C# `GridWriteSession<Coord3>` / `VoxelWriteSession` 的 TS 对等实现（客户端子集）。
 * 语义：一事务多格写入 ⇒ 版本只自增 1 次、只发布一条变更批、脏块含 1 格邻域。
 */
import { chunkKeyId, type Coord3 } from './coord3.js';
import { regionChunks, type DirtyChunk, type DirtyTracker } from './dirty-tracker.js';
import type { EditStore } from './edit-store.js';
import { equals, type VoxelValue } from './voxel-value.js';

export const WriteRejection = {
  None: 'None',
  OutOfRange: 'OutOfRange',
  SessionClosed: 'SessionClosed',
  AlreadyCommitted: 'AlreadyCommitted',
} as const;

export type WriteRejection = (typeof WriteRejection)[keyof typeof WriteRejection];

export interface EditStamp {
  readonly formula: number;
  readonly world: number;
  readonly edits: number;
}

export type ChangeKindName = 'Dirty' | 'Compensate' | 'FullResync';

export interface BatchChunk {
  readonly x: number;
  readonly y: number;
  readonly z: number;
  readonly version: number;
}

export interface ChangeBatch {
  readonly sequence: number;
  readonly stamp: EditStamp;
  readonly kind: ChangeKindName;
  readonly chunks: readonly BatchChunk[];
}

export interface CommitResult {
  readonly stamp: EditStamp;
  /** 无实际内容变更时为 null（不发布变更批）。 */
  readonly batch: ChangeBatch | null;
}

interface BufferedWrite {
  readonly cell: Coord3;
  readonly value: VoxelValue;
}

export class WriteSession {
  private readonly cells = new Map<string, BufferedWrite>();
  private readonly priors = new Map<string, VoxelValue | undefined>();
  private applied: BufferedWrite[] = [];
  private committed = false;
  private closed = false;
  private sequence = 0;
  private head = 0;

  constructor(
    private readonly store: EditStore,
    private readonly dirty: DirtyTracker,
    private readonly formula: number,
  ) {}

  get pendingCells(): number {
    return this.cells.size;
  }

  get isCommitted(): boolean {
    return this.committed;
  }

  get isClosed(): boolean {
    return this.closed;
  }

  /** 已发布的变更批序号。 */
  get feedHead(): number {
    return this.head;
  }

  trySet(x: number, y: number, z: number, value: VoxelValue): { accepted: boolean; rejection: WriteRejection } {
    if (this.closed) return { accepted: false, rejection: WriteRejection.SessionClosed };
    if (this.committed) return { accepted: false, rejection: WriteRejection.AlreadyCommitted };

    const cell: Coord3 = { x, y, z };
    this.cells.set(`${x},${y},${z}`, { cell, value });
    return { accepted: true, rejection: WriteRejection.None };
  }

  commit(): CommitResult {
    if (this.closed) throw new Error('会话已关闭');

    const applied: BufferedWrite[] = [];
    for (const write of this.cells.values()) {
      if (!equals(this.store.readCell(write.cell), write.value)) applied.push(write);
    }

    if (applied.length === 0) {
      this.committed = true;
      return { stamp: this.currentStamp(), batch: null };
    }

    this.applied = applied;
    this.dirty.beginChange();

    const chunks: BatchChunk[] = [];
    const seen = new Set<string>();

    for (const write of applied) {
      const id = chunkKeyId(write.cell);
      if (!this.priors.has(id)) this.priors.set(id, this.store.tryGet(write.cell));

      this.store.set(write.cell, write.value);
      this.dirty.markCube(write.cell, 1, this.store.chunkSize);

      for (const chunk of regionChunks(
        { x: write.cell.x - 1, y: write.cell.y - 1, z: write.cell.z - 1 },
        { x: write.cell.x + 1, y: write.cell.y + 1, z: write.cell.z + 1 },
        this.store.chunkSize,
      )) {
        const chunkId = chunkKeyId(chunk);
        if (seen.has(chunkId)) continue;
        seen.add(chunkId);
        chunks.push({ x: chunk.x, y: chunk.y, z: chunk.z, version: this.dirty.currentVersion });
      }
    }

    this.committed = true;
    this.sequence++;
    this.head = this.sequence;

    return {
      stamp: this.currentStamp(),
      batch: {
        sequence: this.sequence,
        stamp: this.currentStamp(),
        kind: 'Dirty',
        chunks,
      },
    };
  }

  rollback(): CommitResult {
    if (this.closed) throw new Error('会话已关闭');

    if (!this.committed) {
      this.cells.clear();
      this.closed = true;
      return { stamp: this.currentStamp(), batch: null };
    }

    this.dirty.beginChange();
    const chunks: BatchChunk[] = [];
    const seen = new Set<string>();

    for (const write of this.applied) {
      const id = chunkKeyId(write.cell);
      const prior = this.priors.get(id);
      if (prior === undefined) this.store.removeOverride(write.cell);
      else this.store.set(write.cell, prior);

      for (const chunk of regionChunks(
        { x: write.cell.x - 1, y: write.cell.y - 1, z: write.cell.z - 1 },
        { x: write.cell.x + 1, y: write.cell.y + 1, z: write.cell.z + 1 },
        this.store.chunkSize,
      )) {
        const chunkId = chunkKeyId(chunk);
        if (seen.has(chunkId)) continue;
        seen.add(chunkId);
        chunks.push({ x: chunk.x, y: chunk.y, z: chunk.z, version: this.dirty.currentVersion });
      }
    }

    this.closed = true;
    this.sequence++;
    this.head = this.sequence;

    return {
      stamp: this.currentStamp(),
      batch: { sequence: this.sequence, stamp: this.currentStamp(), kind: 'Compensate', chunks },
    };
  }

  dispose(): void {
    if (this.closed) return;
    this.cells.clear();
    this.closed = true;
  }

  /** 内核级脏块快照（对应 `DrainDirty`）。 */
  drainDirty(): DirtyChunk[] {
    return this.dirty.drain();
  }

  private currentStamp(): EditStamp {
    return { formula: this.formula, world: this.dirty.currentVersion, edits: this.store.revision };
  }
}

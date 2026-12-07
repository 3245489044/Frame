import {
  AIR,
  EditStore,
  DirtyTracker,
  isAir,
  type Coord3,
  type VoxelValue,
} from 'engine-core-ts';
import type { CellRef, DestructionProfile, TileDesc, Vec3 } from './types.js';
import { cellSizeM } from './types.js';

/** 一个岛 = 一块局部矩阵 + 稀疏编辑 + 脏块。尺寸上限由世界在挂载时检查。 */
export class Island {
  readonly edits: EditStore;
  readonly dirty = new DirtyTracker();
  readonly cellM: number;
  private readonly nx: number;
  private readonly ny: number;
  private readonly nz: number;

  constructor(
    readonly tile: TileDesc,
    readonly profile: DestructionProfile,
  ) {
    this.cellM = cellSizeM(profile);
    this.nx = tile.size[0];
    this.ny = tile.size[1];
    this.nz = tile.size[2];
    // chunkSize 固定 32：与 engine-core-ts 的默认一致，脏块粒度 = 32 格。
    this.edits = new EditStore(32);
  }

  get size(): readonly [number, number, number] {
    return [this.nx, this.ny, this.nz];
  }

  get cellCount(): number {
    return this.nx * this.ny * this.nz;
  }

  get overrideCount(): number {
    return this.edits.totalOverrides;
  }

  inBounds(i: number, j: number, k: number): boolean {
    return i >= 0 && i < this.nx && j >= 0 && j < this.ny && k >= 0 && k < this.nz;
  }

  /** 格下标 → 格最小角的局部米坐标。 */
  cellOriginM(i: number, j: number, k: number): Vec3 {
    const o = this.tile.originM;
    return { x: o.x + i * this.cellM, y: o.y + j * this.cellM, z: o.z + k * this.cellM };
  }

  /** 局部米坐标 → 格下标（向下取整，可能越界，调用方需自行判定）。 */
  cellAtLocalM(p: Vec3): CellRef {
    const o = this.tile.originM;
    return {
      i: Math.floor((p.x - o.x) / this.cellM),
      j: Math.floor((p.y - o.y) / this.cellM),
      k: Math.floor((p.z - o.z) / this.cellM),
    };
  }

  containsLocalM(p: Vec3): boolean {
    const c = this.cellAtLocalM(p);
    return this.inBounds(c.i, c.j, c.k);
  }

  /** 当前值：编辑覆盖优先，否则解析基底。 */
  read(i: number, j: number, k: number): VoxelValue {
    if (!this.inBounds(i, j, k)) return AIR;
    const override = this.edits.tryGet({ x: i, y: j, z: k });
    if (override !== undefined) return override;
    return this.tile.base.sample(i, j, k);
  }

  isSolid(i: number, j: number, k: number): boolean {
    if (!this.inBounds(i, j, k)) return false;
    return !isAir(this.read(i, j, k));
  }

  /** 一次事务挖掉全部格；返回实际从实心变空心的格数。 */
  carve(cells: Iterable<CellRef>): number {
    // 先去重并过滤：同一格在同一批里出现两次只算一次。
    const unique = new Set<string>();
    const pending: Coord3[] = [];
    for (const c of cells) {
      if (!this.inBounds(c.i, c.j, c.k)) continue;
      const key = `${c.i},${c.j},${c.k}`;
      if (unique.has(key)) continue;
      unique.add(key);
      if (isAir(this.read(c.i, c.j, c.k))) continue;
      pending.push({ x: c.i, y: c.j, z: c.k });
    }
    if (pending.length === 0) return 0;

    // 不用 WriteSession：它以 AIR 为「无覆盖基底」，会把「air 覆盖实心基底」当成无操作过滤掉。
    // 这里直接写 EditStore，并按 WriteSession 的规则自己做一次 version + 脏块标记。
    this.dirty.beginChange();
    for (const coord of pending) {
      this.edits.set(coord, AIR);
      this.dirty.markCube(coord, 1, this.edits.chunkSize);
    }
    return pending.length;
  }

  /** 统计实占格（按当前编辑状态）。整岛扫描，仅用于诊断与小岛重建。 */
  solidCount(): number {
    let count = 0;
    for (let i = 0; i < this.nx; i++) {
      for (let j = 0; j < this.ny; j++) {
        for (let k = 0; k < this.nz; k++) {
          if (this.isSolid(i, j, k)) count++;
        }
      }
    }
    return count;
  }
}

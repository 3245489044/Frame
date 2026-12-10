/**
 * 均匀网格空间索引（XZ 平面）。
 *
 * 这是**通用设施**：只认"一个数值 key + 一个平面坐标"，不知道实体、组件、敌人、
 * 弹药这些游戏概念。使用方把 `Entity`（本身就是 number）或任意自增 id 当 key 存进来，
 * 再用 `collectCircle / nearest` 拿回候选集合，自己按业务规则筛选。
 *
 * 为什么是网格而不是 BVH / 四叉树：
 * - 使用场景是"每帧几十到几万个动态点、查询半径远小于场景尺寸"，网格插入/移动是 O(1)；
 * - 没有平衡树重建、没有分裂阈值，重放时插入顺序一致就得到一致结果；
 * - 查询结果的排序在 `collectCircle` 里显式做（距离 → key），不依赖桶的遍历顺序。
 *
 * 坐标系约定：格子 key 由 `floor(x / cellSize)` 打包成整数，坐标绝对值上限
 * 32768 × cellSize（默认 8m 格 → ±262km），超出直接抛错，避免不同坐标撞进同一格。
 */

export interface SpatialHit {
  readonly key: number;
  readonly x: number;
  readonly z: number;
  /** 平面距离（已开方）。 */
  readonly distance: number;
}

const CELL_OFFSET = 32768;
const CELL_SPAN = 65536;
const CELL_LIMIT = 32767;

export class SpatialHash {
  private readonly cellSize: number;
  private readonly invCell: number;
  private readonly positions = new Map<number, { x: number; z: number }>();
  private readonly buckets = new Map<number, number[]>();

  constructor(cellSize = 8) {
    if (!Number.isFinite(cellSize) || cellSize <= 0) {
      throw new Error(`SpatialHash 的 cellSize 必须是正数，收到 ${cellSize}`);
    }
    this.cellSize = cellSize;
    this.invCell = 1 / cellSize;
  }

  get size(): number {
    return this.positions.size;
  }

  /** 格子边长（诊断用）。 */
  get cell(): number {
    return this.cellSize;
  }

  /** 插入或更新位置（同 key 重复插入等价于移动）。 */
  insert(key: number, x: number, z: number): void {
    const cell = this.cellOf(x, z);
    const existing = this.positions.get(key);
    if (existing) {
      const oldCell = this.cellOf(existing.x, existing.z);
      if (oldCell !== cell) {
        this.detach(oldCell, key);
        this.attach(cell, key);
      }
      existing.x = x;
      existing.z = z;
      return;
    }
    this.positions.set(key, { x, z });
    this.attach(cell, key);
  }

  /** 与 `insert` 同义；单独留一个名字让调用点读起来是"移动"而不是"重新插入"。 */
  move(key: number, x: number, z: number): void {
    this.insert(key, x, z);
  }

  remove(key: number): boolean {
    const position = this.positions.get(key);
    if (!position) return false;
    this.detach(this.cellOf(position.x, position.z), key);
    this.positions.delete(key);
    return true;
  }

  has(key: number): boolean {
    return this.positions.has(key);
  }

  get(key: number): { readonly x: number; readonly z: number } | undefined {
    return this.positions.get(key);
  }

  clear(): void {
    this.positions.clear();
    this.buckets.clear();
  }

  /**
   * 半径查询并**排序**：距离升序，同距离按 key 升序。
   * 复用一个输出数组可避免每帧分配（`out.length = 0` 后重填）。
   */
  collectCircle(x: number, z: number, radius: number, out: SpatialHit[] = []): SpatialHit[] {
    out.length = 0;
    if (!(radius >= 0)) return out;
    const r2 = radius * radius;
    this.scan(x, z, radius, (key, px, pz, _dx, _dz, d2) => {
      if (d2 > r2) return;
      out.push({ key, x: px, z: pz, distance: Math.sqrt(d2) });
    });
    out.sort((a, b) => a.distance - b.distance || a.key - b.key);
    return out;
  }

  /** 半径查询的零分配版本：命中即回调，顺序不保证（桶遍历顺序）。 */
  queryCircle(
    x: number,
    z: number,
    radius: number,
    visit: (key: number, x: number, z: number, distance: number) => void,
  ): void {
    if (!(radius >= 0)) return;
    const r2 = radius * radius;
    this.scan(x, z, radius, (key, px, pz, _dx, _dz, d2) => {
      if (d2 > r2) return;
      visit(key, px, pz, Math.sqrt(d2));
    });
  }

  /** 半径内最近的一个；等距时取 key 小的，保证可重放。 */
  nearest(x: number, z: number, radius: number): SpatialHit | null {
    if (!(radius >= 0)) return null;
    const r2 = radius * radius;
    let best: SpatialHit | null = null;
    this.scan(x, z, radius, (key, px, pz, _dx, _dz, d2) => {
      if (d2 > r2) return;
      const distance = Math.sqrt(d2);
      if (!best || distance < best.distance || (distance === best.distance && key < best.key)) {
        best = { key, x: px, z: pz, distance };
      }
    });
    return best;
  }

  // ── 内部 ────────────────────────────────────────────────────────────────

  private scan(
    x: number,
    z: number,
    radius: number,
    visit: (key: number, x: number, z: number, dx: number, dz: number, d2: number) => void,
  ): void {
    const minCx = Math.floor((x - radius) * this.invCell);
    const maxCx = Math.floor((x + radius) * this.invCell);
    const minCz = Math.floor((z - radius) * this.invCell);
    const maxCz = Math.floor((z + radius) * this.invCell);
    for (let cx = minCx; cx <= maxCx; cx++) {
      for (let cz = minCz; cz <= maxCz; cz++) {
        const bucket = this.buckets.get(this.cellKey(cx, cz));
        if (!bucket) continue;
        for (let i = 0; i < bucket.length; i++) {
          const key = bucket[i];
          const position = this.positions.get(key);
          if (!position) continue;
          const dx = position.x - x;
          const dz = position.z - z;
          visit(key, position.x, position.z, dx, dz, dx * dx + dz * dz);
        }
      }
    }
  }

  private cellOf(x: number, z: number): number {
    if (!Number.isFinite(x) || !Number.isFinite(z)) {
      throw new Error(`SpatialHash 收到非有限坐标: (${x}, ${z})`);
    }
    const cx = Math.floor(x * this.invCell);
    const cz = Math.floor(z * this.invCell);
    if (Math.abs(cx) > CELL_LIMIT || Math.abs(cz) > CELL_LIMIT) {
      throw new Error(
        `SpatialHash 坐标超出格子索引范围: (${x}, ${z})，上限 ${CELL_LIMIT * this.cellSize}m`,
      );
    }
    return this.cellKey(cx, cz);
  }

  private cellKey(cx: number, cz: number): number {
    return (cx + CELL_OFFSET) * CELL_SPAN + (cz + CELL_OFFSET);
  }

  private attach(cell: number, key: number): void {
    let bucket = this.buckets.get(cell);
    if (!bucket) {
      bucket = [];
      this.buckets.set(cell, bucket);
    }
    bucket.push(key);
  }

  private detach(cell: number, key: number): void {
    const bucket = this.buckets.get(cell);
    if (!bucket) return;
    const index = bucket.indexOf(key);
    if (index < 0) return;
    bucket[index] = bucket[bucket.length - 1];
    bucket.pop();
    if (bucket.length === 0) this.buckets.delete(cell);
  }
}

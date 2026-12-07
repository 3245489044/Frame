/**
 * 栅格导航：纯数据、零 THREE、可在 Node 里直接测试。
 *
 * 输入是碰撞盒的 AABB（任意来源：关卡声明、烘焙产物、运行时扫描），
 * 按"身形净空"把不可走格子涂黑；输出是八邻域 A* 路径（含起终点吸附与视线平滑）。
 * 只解决"绕开体积障碍"，不解决局部推挤、跳跃或高低差——那些属于各自的运动层。
 *
 * 与具体作品的解耦点：随机采样只接收 `NavRandom`（只要 `next()` 返回 [0,1)）；
 * 关卡尺寸、格距、净空全部由调用方传入，本文件不假设任何世界尺度。
 */

import { clamp, clampInt } from "../math/num.js";

export interface NavBox {
  readonly minX: number;
  readonly minZ: number;
  readonly maxX: number;
  readonly maxZ: number;
}

export interface NavPoint {
  readonly x: number;
  readonly z: number;
}

export interface NavGridOptions {
  readonly minX: number;
  readonly minZ: number;
  readonly maxX: number;
  readonly maxZ: number;
  /** 采样格，默认 1m；范围 0.5–2m。 */
  readonly cell?: number;
  /** 身形净空，默认 0.6m。 */
  readonly clearance?: number;
  /** 上限，超过则自动放大 cell，默认 120000 格。 */
  readonly maxCells?: number;
}

/** 随机源接口：`next()` 返回 [0,1)。传 `createRng(seed)` 即可复现。 */
export interface NavRandom {
  next(): number;
}

/** `buildNavGrid` 的烘焙参数：只给默认值，作品侧要调就整体覆盖。 */
export interface NavBakeOptions {
  readonly cell?: number;
  readonly clearance?: number;
  /** 包围盒外扩，默认 2m（给起终点吸附留余量）。 */
  readonly pad?: number;
  readonly maxCells?: number;
}

const MIN_CELL = 0.5;
const MAX_CELL = 2;
const MAX_NEAREST_RING = 10;
const MAX_ASTAR_EXPANSIONS = 80000;
/** 视线采样的格数密度：每格 4 个采样点，避免斜穿薄墙时漏检。 */
const SEGMENT_SAMPLES_PER_CELL = 4;

const DEFAULT_CELL = 1;
const DEFAULT_CLEARANCE = 0.6;
const DEFAULT_MAX_CELLS = 120000;
const BAKE_CELL = 0.5;
const BAKE_CLEARANCE = 0.55;
const BAKE_PAD = 2;

/** 八邻域步长。 */
const DIRS: readonly (readonly [number, number, number])[] = [
  [1, 0, 1],
  [-1, 0, 1],
  [0, 1, 1],
  [0, -1, 1],
  [1, 1, Math.SQRT2],
  [1, -1, Math.SQRT2],
  [-1, 1, Math.SQRT2],
  [-1, -1, Math.SQRT2],
];

/** 按盒子包围盒 + 外扩直接烘焙；调用方不必自己再算一遍 min/max。 */
export function buildNavGrid(boxes: readonly NavBox[], options: NavBakeOptions = {}): NavGrid {
  let minX = Infinity;
  let minZ = Infinity;
  let maxX = -Infinity;
  let maxZ = -Infinity;
  for (const box of boxes) {
    minX = Math.min(minX, box.minX);
    minZ = Math.min(minZ, box.minZ);
    maxX = Math.max(maxX, box.maxX);
    maxZ = Math.max(maxZ, box.maxZ);
  }
  if (!Number.isFinite(minX) || !Number.isFinite(minZ) || !Number.isFinite(maxX) || !Number.isFinite(maxZ)) {
    // 空盒子列表：给一个 1m 的一格网格，避免 NaN 蔓延到 cellOf。
    minX = 0;
    minZ = 0;
    maxX = 1;
    maxZ = 1;
  }
  const pad = options.pad ?? BAKE_PAD;
  return NavGrid.build(boxes, {
    minX: minX - pad,
    minZ: minZ - pad,
    maxX: maxX + pad,
    maxZ: maxZ + pad,
    cell: options.cell ?? BAKE_CELL,
    clearance: options.clearance ?? BAKE_CLEARANCE,
    maxCells: options.maxCells,
  });
}

export class NavGrid {
  readonly cell: number;
  readonly clearance: number;
  readonly cols: number;
  readonly rows: number;
  readonly minX: number;
  readonly minZ: number;
  readonly maxX: number;
  readonly maxZ: number;
  private readonly blocked: Uint8Array;

  private constructor(
    bounds: NavGridOptions,
    cell: number,
    clearance: number,
    cols: number,
    rows: number,
    blocked: Uint8Array,
  ) {
    this.minX = bounds.minX;
    this.minZ = bounds.minZ;
    this.maxX = bounds.maxX;
    this.maxZ = bounds.maxZ;
    this.cell = cell;
    this.clearance = clearance;
    this.cols = cols;
    this.rows = rows;
    this.blocked = blocked;
  }

  static build(boxes: readonly NavBox[], options: NavGridOptions): NavGrid {
    const requested = clamp(options.cell ?? DEFAULT_CELL, MIN_CELL, MAX_CELL);
    const clearance = Math.max(0, options.clearance ?? DEFAULT_CLEARANCE);
    const width = Math.max(requested, options.maxX - options.minX);
    const depth = Math.max(requested, options.maxZ - options.minZ);
    const maxCells = options.maxCells ?? DEFAULT_MAX_CELLS;
    let cell = requested;
    while (Math.ceil(width / cell) * Math.ceil(depth / cell) > maxCells && cell < MAX_CELL) {
      cell = Math.min(MAX_CELL, cell * 1.25);
    }
    cell = clamp(cell, MIN_CELL, MAX_CELL);

    const cols = Math.max(1, Math.ceil(width / cell));
    const rows = Math.max(1, Math.ceil(depth / cell));
    const blocked = new Uint8Array(cols * rows);

    for (const box of boxes) {
      if (![box.minX, box.minZ, box.maxX, box.maxZ].every(Number.isFinite)) continue;
      const minX = Math.min(box.minX, box.maxX) - clearance;
      const maxX = Math.max(box.minX, box.maxX) + clearance;
      const minZ = Math.min(box.minZ, box.maxZ) - clearance;
      const maxZ = Math.max(box.minZ, box.maxZ) + clearance;
      if (maxX < options.minX || minX > options.maxX || maxZ < options.minZ || minZ > options.maxZ) continue;
      // 只涂黑格心落在膨胀盒里的格子；按盒子覆盖的整格涂黑会把障碍凭空外扩半格。
      const i0 = clampInt(Math.ceil((minX - options.minX) / cell - 0.5), 0, cols - 1);
      const i1 = clampInt(Math.floor((maxX - options.minX) / cell - 0.5), 0, cols - 1);
      const j0 = clampInt(Math.ceil((minZ - options.minZ) / cell - 0.5), 0, rows - 1);
      const j1 = clampInt(Math.floor((maxZ - options.minZ) / cell - 0.5), 0, rows - 1);
      if (i1 < i0 || j1 < j0) continue;
      for (let j = j0; j <= j1; j++) {
        const offset = j * cols;
        for (let i = i0; i <= i1; i++) blocked[offset + i] = 1;
      }
    }

    return new NavGrid(options, cell, clearance, cols, rows, blocked);
  }

  cellOf(x: number, z: number): { i: number; j: number } | null {
    const i = Math.floor((x - this.minX) / this.cell);
    const j = Math.floor((z - this.minZ) / this.cell);
    if (i < 0 || j < 0 || i >= this.cols || j >= this.rows) return null;
    return { i, j };
  }

  /** 格心坐标（格子编号允许越界，调用方自己夹取）。 */
  centerOf(i: number, j: number): NavPoint {
    return {
      x: this.minX + (i + 0.5) * this.cell,
      z: this.minZ + (j + 0.5) * this.cell,
    };
  }

  walkableAt(x: number, z: number): boolean {
    const cell = this.cellOf(x, z);
    return cell !== null && this.blocked[cell.j * this.cols + cell.i] === 0;
  }

  /** 找最近的可走格；默认最多外扩 10 格。 */
  nearestWalkable(x: number, z: number, maxRing = MAX_NEAREST_RING): NavPoint | null {
    const start = this.cellOf(x, z);
    if (start && this.walkableAtCell(start.i, start.j)) return this.centerOf(start.i, start.j);
    // 越界时把查询点夹进网格再搜，避免"地图外一律无解"。
    const originI = clampInt(Math.floor((x - this.minX) / this.cell), 0, this.cols - 1);
    const originJ = clampInt(Math.floor((z - this.minZ) / this.cell), 0, this.rows - 1);
    for (let ring = 1; ring <= maxRing; ring++) {
      let best: NavPoint | null = null;
      let bestDistance = Infinity;
      const i0 = Math.max(0, originI - ring);
      const i1 = Math.min(this.cols - 1, originI + ring);
      const j0 = Math.max(0, originJ - ring);
      const j1 = Math.min(this.rows - 1, originJ + ring);
      for (let j = j0; j <= j1; j++) {
        for (let i = i0; i <= i1; i++) {
          if (Math.abs(i - originI) !== ring && Math.abs(j - originJ) !== ring) continue;
          if (!this.walkableAtCell(i, j)) continue;
          const center = this.centerOf(i, j);
          const distance = Math.hypot(center.x - x, center.z - z);
          if (distance < bestDistance) {
            best = center;
            bestDistance = distance;
          }
        }
      }
      // 只在最近一圈里比较：更外一圈再近也不如已找到的。
      if (best) return best;
    }
    return null;
  }

  /** 从 a 到 b 的栅格视线：沿线段按 1/4 格采样，经过的格子都必须可走。 */
  segmentWalkable(a: NavPoint, b: NavPoint): boolean {
    const distance = Math.hypot(b.x - a.x, b.z - a.z);
    const steps = Math.max(1, Math.ceil(distance / (this.cell / SEGMENT_SAMPLES_PER_CELL)));
    for (let index = 0; index <= steps; index++) {
      const t = index / steps;
      if (!this.walkableAt(a.x + (b.x - a.x) * t, a.z + (b.z - a.z) * t)) return false;
    }
    return true;
  }

  /** 终点不可达（或超出扩展预算）时返回 null；否则返回已平滑、不含起点的 waypoint 列。 */
  findPath(start: NavPoint, goal: NavPoint): NavPoint[] | null {
    const startCell = this.nearestCell(start);
    const goalCell = this.nearestCell(goal);
    if (!startCell || !goalCell) return null;
    const startIndex = startCell.j * this.cols + startCell.i;
    const goalIndex = goalCell.j * this.cols + goalCell.i;
    if (startIndex === goalIndex) return [{ ...goal }];

    const total = this.cols * this.rows;
    const gScore = new Float32Array(total).fill(Infinity);
    const parent = new Int32Array(total).fill(-1);
    const closed = new Uint8Array(total);
    const heap = new MinHeap();
    gScore[startIndex] = 0;
    heap.push(startIndex, this.heuristic(startCell.i, startCell.j, goalCell.i, goalCell.j));

    let expansions = 0;
    while (heap.size > 0 && expansions < MAX_ASTAR_EXPANSIONS) {
      const index = heap.pop();
      if (index < 0 || closed[index]) continue;
      closed[index] = 1;
      expansions++;
      if (index === goalIndex) {
        return this.reconstruct(parent, startIndex, goalIndex, start, goal);
      }
      const i = index % this.cols;
      const j = Math.floor(index / this.cols);
      for (const [dx, dz, cost] of DIRS) {
        const ni = i + dx;
        const nj = j + dz;
        if (!this.walkableAtCell(ni, nj)) continue;
        // 斜走不允许切角：两个正交邻居必须都可走。
        if (dx !== 0 && dz !== 0 && (!this.walkableAtCell(i + dx, j) || !this.walkableAtCell(i, j + dz))) {
          continue;
        }
        const neighbor = nj * this.cols + ni;
        if (closed[neighbor]) continue;
        const tentative = gScore[index] + cost;
        if (tentative >= gScore[neighbor]) continue;
        gScore[neighbor] = tentative;
        parent[neighbor] = index;
        heap.push(neighbor, tentative + this.heuristic(ni, nj, goalCell.i, goalCell.j));
      }
    }
    return null;
  }

  /** 在 center 附近 radius 内随机取一个可走点；取不到则退化为最近点。 */
  randomWalkable(random: NavRandom, center: NavPoint, radius = 6): NavPoint | null {
    const start = this.nearestWalkable(center.x, center.z);
    if (!start) return null;
    for (let attempt = 0; attempt < 24; attempt++) {
      const angle = random.next() * Math.PI * 2;
      const distance = Math.sqrt(random.next()) * radius;
      const x = center.x + Math.cos(angle) * distance;
      const z = center.z + Math.sin(angle) * distance;
      if (this.walkableAt(x, z)) return { x, z };
    }
    return start;
  }

  private nearestCell(point: NavPoint): { i: number; j: number } | null {
    const direct = this.cellOf(point.x, point.z);
    if (direct && this.walkableAtCell(direct.i, direct.j)) return direct;
    const near = this.nearestWalkable(point.x, point.z);
    return near ? this.cellOf(near.x, near.z) : null;
  }

  private walkableAtCell(i: number, j: number): boolean {
    if (i < 0 || j < 0 || i >= this.cols || j >= this.rows) return false;
    return this.blocked[j * this.cols + i] === 0;
  }

  private heuristic(i: number, j: number, goalI: number, goalJ: number): number {
    const dx = Math.abs(i - goalI);
    const dz = Math.abs(j - goalJ);
    return Math.max(dx, dz) + (Math.SQRT2 - 1) * Math.min(dx, dz);
  }

  private reconstruct(
    parent: Int32Array,
    startIndex: number,
    goalIndex: number,
    start: NavPoint,
    goal: NavPoint,
  ): NavPoint[] | null {
    const cells: number[] = [];
    let index = goalIndex;
    let guard = 0;
    while (index !== -1 && guard++ <= this.cols * this.rows) {
      cells.push(index);
      if (index === startIndex) break;
      index = parent[index];
    }
    if (cells[cells.length - 1] !== startIndex) return null;
    cells.reverse();

    const points: NavPoint[] = [{ ...start }];
    for (const cell of cells) {
      // 起点格已由精确起点代表，再塞一份格心只会让平滑多算一段。
      if (cell === startIndex) continue;
      points.push(this.centerOf(cell % this.cols, Math.floor(cell / this.cols)));
    }
    if (this.walkableAt(goal.x, goal.z)) points.push({ ...goal });

    // 视线平滑：从锚点往后找最远的直连点，减少栅格锯齿。
    const smoothed: NavPoint[] = [points[0]];
    let anchor = 0;
    while (anchor < points.length - 1) {
      let next = anchor + 1;
      for (let candidate = points.length - 1; candidate > anchor + 1; candidate--) {
        if (this.segmentWalkable(points[anchor], points[candidate])) {
          next = candidate;
          break;
        }
      }
      smoothed.push(points[next]);
      anchor = next;
    }
    // 起点不参与跟随，避免敌人先回头。
    return smoothed.slice(1);
  }
}

class MinHeap {
  private readonly items: number[] = [];
  private readonly costs: number[] = [];

  get size(): number {
    return this.items.length;
  }

  push(item: number, cost: number): void {
    this.items.push(item);
    this.costs.push(cost);
    let index = this.items.length - 1;
    while (index > 0) {
      const parent = (index - 1) >> 1;
      if (this.costs[parent] <= this.costs[index]) break;
      this.swap(parent, index);
      index = parent;
    }
  }

  pop(): number {
    if (this.items.length === 0) return -1;
    const top = this.items[0];
    const lastItem = this.items.pop()!;
    const lastCost = this.costs.pop()!;
    if (this.items.length > 0) {
      this.items[0] = lastItem;
      this.costs[0] = lastCost;
      let index = 0;
      for (;;) {
        const left = index * 2 + 1;
        const right = left + 1;
        let smallest = index;
        if (left < this.items.length && this.costs[left] < this.costs[smallest]) smallest = left;
        if (right < this.items.length && this.costs[right] < this.costs[smallest]) smallest = right;
        if (smallest === index) break;
        this.swap(smallest, index);
        index = smallest;
      }
    }
    return top;
  }

  private swap(a: number, b: number): void {
    [this.items[a], this.items[b]] = [this.items[b], this.items[a]];
    [this.costs[a], this.costs[b]] = [this.costs[b], this.costs[a]];
  }
}

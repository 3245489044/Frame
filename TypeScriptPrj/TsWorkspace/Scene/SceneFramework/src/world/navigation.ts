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

/**
 * 一张世界坐标格网（地形高度场、可达性图、遮罩图都符合这个形状）。
 * `(i,j)` 对应的世界点是 `(x0 + i * cell, z0 + j * cell)`，与场采样口径一致。
 */
export interface NavWorldGrid {
  readonly x0: number;
  readonly z0: number;
  readonly cell: number;
  readonly nx: number;
  readonly nz: number;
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

/**
 * 八邻域步长，拆成三个平表：热循环里按下标取，避免每次解构数组元组。
 * 顺序与旧的 `[dx, dz, cost]` 列表完全一致——顺序变了路径的平局结果就会变。
 */
const DIR_X = new Int8Array([1, -1, 0, 0, 1, 1, -1, -1]);
const DIR_Z = new Int8Array([0, 0, 1, -1, 1, -1, 1, -1]);
const DIR_COST = new Float64Array([1, 1, 1, 1, Math.SQRT2, Math.SQRT2, Math.SQRT2, Math.SQRT2]);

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
  /**
   * A* 的工作区，按网格尺寸缓存一次。
   *
   * 原来每次 findPath 都要 `new Float32Array(total).fill(Infinity)` ×2 + `new Uint8Array(total)`，
   * 96256 格就是 0.87MB/次；敌人 0.5s 一次寻路、场上几只就是每秒十几 MB 的垃圾。
   * 现在改成"代际戳"：不 fill，只把本代访问过的格子标成当前代，读之前先比戳。
   */
  private scratch: PathScratch | null = null;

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

  /**
   * 把指定坐标落在的导航格涂黑（不可走）。
   * 供产品侧叠加地形可达性：孤立断坎格不该进敌人可走域；可跳接格不在此列。
   */
  blockAt(x: number, z: number): void {
    const cell = this.cellOf(x, z);
    if (!cell) return;
    this.blocked[cell.j * this.cols + cell.i] = 1;
  }

  /**
   * 按一张世界坐标格网批量涂黑：`(i,j)` 先用格网自身还原世界坐标，再映射到导航格。
   *
   * 这是给"可达性/遮罩图和导航网格步长不同"的场景用的：调用方只描述格网里哪些格该挡，
   * 不需要知道两个网格的原点和步长。注意坐标取格点为 `x0 + i*cell`（与高度场采样一致），
   * 不是格心；若来源是格心，调用方自行加 `cell/2`。
   *
   * @returns 实际涂黑的导航格数（落在导航范围外的格不计）。
   */
  blockWorldCells(grid: NavWorldGrid, isBlocked: (i: number, j: number) => boolean): number {
    let blocked = 0;
    for (let j = 0; j < grid.nz; j++) {
      const z = grid.z0 + j * grid.cell;
      for (let i = 0; i < grid.nx; i++) {
        if (!isBlocked(i, j)) continue;
        const cell = this.cellOf(grid.x0 + i * grid.cell, z);
        if (!cell) continue;
        this.blocked[cell.j * this.cols + cell.i] = 1;
        blocked++;
      }
    }
    return blocked;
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
    const cols = this.cols;
    const rows = this.rows;
    const startIndex = startCell.j * cols + startCell.i;
    const goalIndex = goalCell.j * cols + goalCell.i;
    if (startIndex === goalIndex) return [{ ...goal }];

    const scratch = this.scratchFor(cols * rows);
    const gen = nextGeneration(scratch);
    const touched = scratch.touched;
    const closed = scratch.closed;
    const g = scratch.g;
    const parent = scratch.parent;
    const heap = scratch.heap;
    const blocked = this.blocked;
    const goalI = goalCell.i;
    const goalJ = goalCell.j;
    heap.clear();

    g[startIndex] = 0;
    touched[startIndex] = gen;
    heap.push(startIndex, heuristic(startCell.i, startCell.j, goalI, goalJ));

    let expansions = 0;
    while (heap.size > 0 && expansions < MAX_ASTAR_EXPANSIONS) {
      const index = heap.pop();
      if (index < 0 || closed[index] === gen) continue;
      closed[index] = gen;
      expansions++;
      if (index === goalIndex) {
        return this.reconstruct(parent, startIndex, goalIndex, start, goal);
      }
      const i = index % cols;
      const j = (index - i) / cols;
      const gIndex = g[index];
      for (let d = 0; d < 8; d++) {
        const dx = DIR_X[d];
        const dz = DIR_Z[d];
        const ni = i + dx;
        const nj = j + dz;
        if (ni < 0 || ni >= cols || nj < 0 || nj >= rows) continue;
        const neighbor = nj * cols + ni;
        if (blocked[neighbor] !== 0) continue;
        // 斜走不允许切角：两个正交邻居（i+dx,j）与（i,j+dz）必须都可走。
        if (dx !== 0 && dz !== 0 && (blocked[index + dx] !== 0 || blocked[nj * cols + i] !== 0)) continue;
        if (closed[neighbor] === gen) continue;
        const tentative = gIndex + DIR_COST[d];
        if (touched[neighbor] === gen && tentative >= g[neighbor]) continue;
        touched[neighbor] = gen;
        g[neighbor] = tentative;
        parent[neighbor] = index;
        heap.push(neighbor, tentative + heuristic(ni, nj, goalI, goalJ));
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

  /** 取（或按当前网格尺寸重建）A* 工作区；尺寸只能随网格变，网格本身不可变。 */
  private scratchFor(total: number): PathScratch {
    const current = this.scratch;
    if (current && current.g.length === total) return current;
    const created: PathScratch = {
      gen: 0,
      touched: new Int32Array(total),
      closed: new Int32Array(total),
      g: new Float32Array(total),
      parent: new Int32Array(total),
      heap: new MinHeap(),
    };
    this.scratch = created;
    return created;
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

/** 八邻域最短路径的启发式（octile 距离）。 */
function heuristic(i: number, j: number, goalI: number, goalJ: number): number {
  const dx = Math.abs(i - goalI);
  const dz = Math.abs(j - goalJ);
  return Math.max(dx, dz) + (Math.SQRT2 - 1) * Math.min(dx, dz);
}

/** A* 一次查询的工作区；`touched` / `closed` 存"哪一代访问过"，所以不需要每次清零。 */
interface PathScratch {
  gen: number;
  readonly touched: Int32Array;
  readonly closed: Int32Array;
  readonly g: Float32Array;
  readonly parent: Int32Array;
  readonly heap: MinHeap;
}

/** 取下一个代际；Int32 快用满时整体清零（961 万次查询才会走到一次）。 */
function nextGeneration(scratch: PathScratch): number {
  if (scratch.gen >= 0x7ffffffe) {
    scratch.touched.fill(0);
    scratch.closed.fill(0);
    scratch.gen = 0;
  }
  return ++scratch.gen;
}

class MinHeap {
  private readonly items: number[] = [];
  private readonly costs: number[] = [];

  get size(): number {
    return this.items.length;
  }

  /** 清空但保留底层容量：同一个堆对象在每次寻路里反复使用。 */
  clear(): void {
    this.items.length = 0;
    this.costs.length = 0;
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

/**
 * 可编程验收：把“这张场景能不能走”变成纯数据的栅格审计。
 *
 * 输入只有碰撞盒与若干关键点，不需要 THREE、不需要浏览器：
 * - 以 cell 米为采样格，把每个 AABB 按玩家半径外扩后涂黑；
 * - 从出生点做 4 邻域 BFS，判断撤离点/搜刮点/刷怪点是否可达；
 * - 可选传入“场区内沿”，若可达区域跑到内沿之外，说明围墙漏了口子。
 *
 * 这一步补上了房间图校验看不到的问题：门洞被集装箱堵住、两个房间只在图论上连通、
 * 围墙在两道门之间的接缝断裂——只有按实际碰撞体走一遍才会暴露。
 */

/** 轴对齐碰撞盒（世界平面）。 */
export interface AuditBox {
  readonly minX: number;
  readonly minZ: number;
  readonly maxX: number;
  readonly maxZ: number;
}

export interface AuditPoint {
  readonly id: string;
  readonly x: number;
  readonly z: number;
}

export interface AuditRect {
  readonly minX: number;
  readonly minZ: number;
  readonly maxX: number;
  readonly maxZ: number;
}

export type WalkAuditIssueCode =
  | "invalid-bounds"
  | "start-blocked"
  | "exit-blocked"
  | "exit-unreachable"
  | "point-blocked"
  | "point-unreachable"
  | "escaped-interior";

export interface WalkAuditIssue {
  readonly code: WalkAuditIssueCode;
  readonly message: string;
  readonly point?: string;
}

export interface WalkAuditOptions {
  readonly start: AuditPoint;
  readonly exit: AuditPoint;
  /** 额外必须可达的点（搜刮、刷怪等）。 */
  readonly points?: readonly AuditPoint[];
  /** 采样格（米），默认 0.5；范围 0.25–1。 */
  readonly cell?: number;
  /** 玩家碰撞半径（米），默认 0.35。 */
  readonly radius?: number;
  /** 栅格范围；缺省按碰撞盒与关键点并集外扩 12m。 */
  readonly bounds?: AuditRect;
  /** 场区内沿；可达区域越过它就判定围墙漏口。 */
  readonly interior?: AuditRect;
  /** 把栅格一并返回（排布后修复要用同一份栅格）。 */
  readonly withRaster?: boolean;
}

export interface WalkAuditResult {
  readonly ok: boolean;
  readonly cell: number;
  readonly radius: number;
  readonly bounds: AuditRect;
  readonly cols: number;
  readonly rows: number;
  readonly freeCells: number;
  readonly reachableCells: number;
  readonly pathDistance: number | null;
  readonly startBlocked: boolean;
  readonly exitReachable: boolean;
  readonly blockedPoints: readonly string[];
  readonly unreachablePoints: readonly string[];
  readonly escapedInterior: boolean;
  readonly issues: readonly WalkAuditIssue[];
  /** `withRaster` 打开时返回的栅格本身，供"按同一口径修复"的调用方复用。 */
  readonly raster?: WalkRaster;
}

/**
 * 栅格本身（不解释语义）。
 *
 * 审计与"排布后修复"必须共用**同一份**栅格：栅格原点、采样方式（盒心落在膨胀盒内）、
 * 膨胀半径任何一处不同，两边的"可达/不可达"结论就会打架，修复也会改错物件。
 */
export interface WalkRaster {
  readonly cell: number;
  readonly radius: number;
  readonly bounds: AuditRect;
  readonly cols: number;
  readonly rows: number;
  /** 1 = 被"碰撞盒 + 代理半径"覆盖。 */
  readonly blocked: Uint8Array;
  /** BFS 步数（格）；-1 = 从起点不可达。 */
  readonly distances: Int32Array;
  readonly startIndex: number | null;
  readonly startBlocked: boolean;
  readonly reachableCells: number;
  readonly reachedMinX: number;
  readonly reachedMaxX: number;
  readonly reachedMinZ: number;
  readonly reachedMaxZ: number;
}

export interface WalkRasterOptions {
  readonly start: AuditPoint;
  /** 参与范围推导的其余关键点（终点/内容点），只影响网格外延，不影响语义。 */
  readonly anchors?: readonly AuditPoint[];
  readonly cell?: number;
  readonly radius?: number;
  readonly bounds?: AuditRect;
  readonly interior?: AuditRect;
}

const MIN_CELL = 0.25;
const MAX_CELL = 1;

export function auditWalkability(
  boxes: readonly AuditBox[],
  options: WalkAuditOptions,
): WalkAuditResult {
  const cell = clamp(options.cell ?? 0.5, MIN_CELL, MAX_CELL);
  const radius = Math.max(0, options.radius ?? 0.35);
  const bounds = resolveBounds(boxes, options);
  if (!(bounds.maxX > bounds.minX) || !(bounds.maxZ > bounds.minZ)) {
    return invalidResult(cell, radius, bounds, "审计范围为空：碰撞盒与关键点没有形成有效矩形");
  }

  const raster = walkRaster(boxes, {
    start: options.start,
    anchors: [options.exit, ...(options.points ?? [])],
    cell,
    radius,
    bounds,
    ...(options.interior ? { interior: options.interior } : {}),
  });
  const { cols, rows, blocked, distances, startBlocked } = raster;
  const reachableCells = raster.reachableCells;
  const reachedMinX = raster.reachedMinX;
  const reachedMaxX = raster.reachedMaxX;
  const reachedMinZ = raster.reachedMinZ;
  const reachedMaxZ = raster.reachedMaxZ;
  const exitIndex = cellIndex(bounds, cell, options.exit.x, options.exit.z, cols, rows);
  const exitBlocked = exitIndex === null || blocked[exitIndex] === 1;

  let freeCells = 0;
  // 场区外沿以外是野地：永远不可达，计入分母只会把可走率压成常数，分项对道具失去分辨力。
  // 可达性仍按完整 bounds 泛洪，所以 escaped-interior 的漏口检测不受影响。
  const interior = options.interior;
  for (let index = 0; index < blocked.length; index++) {
    if (blocked[index] === 1) continue;
    if (interior) {
      const i = index % cols;
      const j = (index - i) / cols;
      const x = bounds.minX + (i + 0.5) * cell;
      const z = bounds.minZ + (j + 0.5) * cell;
      if (x < interior.minX || x > interior.maxX || z < interior.minZ || z > interior.maxZ) continue;
    }
    freeCells++;
  }

  const issues: WalkAuditIssue[] = [];
  if (startBlocked) {
    issues.push({ code: "start-blocked", message: "出生点落在碰撞体内部", point: options.start.id });
  }
  if (exitBlocked) {
    issues.push({ code: "exit-blocked", message: "撤离点落在碰撞体内部", point: options.exit.id });
  }
  const exitReachable = exitIndex !== null && distances[exitIndex] >= 0 && !startBlocked;
  if (!exitReachable && !startBlocked && !exitBlocked) {
    issues.push({ code: "exit-unreachable", message: "从出生点无法走到撤离点", point: options.exit.id });
  }

  const blockedPoints: string[] = [];
  const unreachablePoints: string[] = [];
  for (const point of options.points ?? []) {
    const index = cellIndex(bounds, cell, point.x, point.z, cols, rows);
    if (index === null) {
      unreachablePoints.push(point.id);
      issues.push({ code: "point-unreachable", message: `关键点 ${point.id} 在审计范围之外`, point: point.id });
      continue;
    }
    if (blocked[index] === 1) {
      blockedPoints.push(point.id);
      issues.push({ code: "point-blocked", message: `关键点 ${point.id} 落在碰撞体内部`, point: point.id });
      continue;
    }
    if (distances[index] < 0) {
      unreachablePoints.push(point.id);
      issues.push({ code: "point-unreachable", message: `关键点 ${point.id} 从出生点不可达`, point: point.id });
    }
  }

  let escapedInterior = false;
  if (options.interior && reachableCells > 0) {
    const interior = options.interior;
    const tolerance = cell * 0.5;
    if (
      reachedMinX < interior.minX - tolerance ||
      reachedMaxX > interior.maxX + tolerance ||
      reachedMinZ < interior.minZ - tolerance ||
      reachedMaxZ > interior.maxZ + tolerance
    ) {
      escapedInterior = true;
      issues.push({ code: "escaped-interior", message: "可达区域越出场区内沿，围墙存在漏口" });
    }
  }

  return {
    ok: issues.length === 0,
    cell,
    radius,
    bounds,
    cols,
    rows,
    freeCells,
    reachableCells,
    pathDistance: exitIndex !== null && distances[exitIndex] >= 0 ? distances[exitIndex] * cell : null,
    startBlocked,
    exitReachable,
    blockedPoints,
    unreachablePoints,
    escapedInterior,
    issues,
    ...(options.withRaster ? { raster } : {}),
  };
}

/**
 * 只看"能不能走"的栅格：把每个 AABB 按代理半径外扩后涂黑，再从起点做 4 邻域 BFS。
 *
 * 与 `auditWalkability` 共用同一份实现细节（格心采样、范围推导），
 * 区别只在于它不解释"哪个点不可达"，而是把栅格原样交给调用方。
 */
export function walkRaster(boxes: readonly AuditBox[], options: WalkRasterOptions): WalkRaster {
  const cell = clamp(options.cell ?? 0.5, MIN_CELL, MAX_CELL);
  const radius = Math.max(0, options.radius ?? 0.35);
  const anchors = options.anchors ?? [];
  const bounds = resolveBounds(
    boxes,
    {
      start: options.start,
      exit: anchors[0] ?? options.start,
      points: anchors.slice(1),
      ...(options.bounds ? { bounds: options.bounds } : {}),
      ...(options.interior ? { interior: options.interior } : {}),
    },
  );
  const cols = Math.max(1, Math.ceil((bounds.maxX - bounds.minX) / cell));
  const rows = Math.max(1, Math.ceil((bounds.maxZ - bounds.minZ) / cell));
  const blocked = new Uint8Array(cols * rows);

  for (const box of boxes) {
    if (![box.minX, box.minZ, box.maxX, box.maxZ].every(Number.isFinite)) continue;
    const minX = Math.min(box.minX, box.maxX) - radius;
    const maxX = Math.max(box.minX, box.maxX) + radius;
    const minZ = Math.min(box.minZ, box.maxZ) - radius;
    const maxZ = Math.max(box.minZ, box.maxZ) + radius;
    if (maxX < bounds.minX || minX > bounds.maxX || maxZ < bounds.minZ || minZ > bounds.maxZ) continue;
    // 只涂黑“格心落在膨胀盒内”的格子：按盒子覆盖的整格涂黑会把障碍外扩最多一格（0.5m），
    // 贴在集装箱旁 0.4m 的锚点会被误判成“埋在碰撞体里”。盒厚 + 2×半径都大于 cell，
    // 中心采样不会漏过墙体。
    const i0 = clampInt(Math.ceil((minX - bounds.minX) / cell - 0.5), 0, cols - 1);
    const i1 = clampInt(Math.floor((maxX - bounds.minX) / cell - 0.5), 0, cols - 1);
    const j0 = clampInt(Math.ceil((minZ - bounds.minZ) / cell - 0.5), 0, rows - 1);
    const j1 = clampInt(Math.floor((maxZ - bounds.minZ) / cell - 0.5), 0, rows - 1);
    if (i1 < i0 || j1 < j0) continue;
    for (let j = j0; j <= j1; j++) {
      const offset = j * cols;
      for (let i = i0; i <= i1; i++) blocked[offset + i] = 1;
    }
  }

  const startIndex = cellIndex(bounds, cell, options.start.x, options.start.z, cols, rows);
  const startBlocked = startIndex === null || blocked[startIndex] === 1;
  const distances = new Int32Array(cols * rows).fill(-1);
  const queue = new Int32Array(cols * rows);
  let head = 0;
  let tail = 0;
  let reachableCells = 0;
  let reachedMinX = Infinity;
  let reachedMaxX = -Infinity;
  let reachedMinZ = Infinity;
  let reachedMaxZ = -Infinity;

  if (startIndex !== null && !startBlocked) {
    distances[startIndex] = 0;
    queue[tail++] = startIndex;
    while (head < tail) {
      const index = queue[head++];
      reachableCells++;
      const i = index % cols;
      const j = Math.floor(index / cols);
      const x = bounds.minX + (i + 0.5) * cell;
      const z = bounds.minZ + (j + 0.5) * cell;
      if (x < reachedMinX) reachedMinX = x;
      if (x > reachedMaxX) reachedMaxX = x;
      if (z < reachedMinZ) reachedMinZ = z;
      if (z > reachedMaxZ) reachedMaxZ = z;

      const distance = distances[index] + 1;
      if (i > 0 && distances[index - 1] < 0 && blocked[index - 1] === 0) {
        distances[index - 1] = distance;
        queue[tail++] = index - 1;
      }
      if (i + 1 < cols && distances[index + 1] < 0 && blocked[index + 1] === 0) {
        distances[index + 1] = distance;
        queue[tail++] = index + 1;
      }
      if (j > 0 && distances[index - cols] < 0 && blocked[index - cols] === 0) {
        distances[index - cols] = distance;
        queue[tail++] = index - cols;
      }
      if (j + 1 < rows && distances[index + cols] < 0 && blocked[index + cols] === 0) {
        distances[index + cols] = distance;
        queue[tail++] = index + cols;
      }
    }
  }

  return {
    cell,
    radius,
    bounds,
    cols,
    rows,
    blocked,
    distances,
    startIndex,
    startBlocked,
    reachableCells,
    reachedMinX,
    reachedMaxX,
    reachedMinZ,
    reachedMaxZ,
  };
}

function resolveBounds(boxes: readonly AuditBox[], options: WalkAuditOptions): AuditRect {
  if (options.bounds) return options.bounds;
  let minX = options.start.x;
  let maxX = options.start.x;
  let minZ = options.start.z;
  let maxZ = options.start.z;
  for (const point of [options.exit, ...(options.points ?? [])]) {
    minX = Math.min(minX, point.x);
    maxX = Math.max(maxX, point.x);
    minZ = Math.min(minZ, point.z);
    maxZ = Math.max(maxZ, point.z);
  }
  for (const box of boxes) {
    minX = Math.min(minX, box.minX);
    maxX = Math.max(maxX, box.maxX);
    minZ = Math.min(minZ, box.minZ);
    maxZ = Math.max(maxZ, box.maxZ);
  }
  if (options.interior) {
    minX = Math.min(minX, options.interior.minX);
    maxX = Math.max(maxX, options.interior.maxX);
    minZ = Math.min(minZ, options.interior.minZ);
    maxZ = Math.max(maxZ, options.interior.maxZ);
  }
  const pad = 12;
  return { minX: minX - pad, minZ: minZ - pad, maxX: maxX + pad, maxZ: maxZ + pad };
}

function cellIndex(
  bounds: AuditRect,
  cell: number,
  x: number,
  z: number,
  cols: number,
  rows: number,
): number | null {
  if (!Number.isFinite(x) || !Number.isFinite(z)) return null;
  const i = Math.floor((x - bounds.minX) / cell);
  const j = Math.floor((z - bounds.minZ) / cell);
  if (i < 0 || j < 0 || i >= cols || j >= rows) return null;
  return j * cols + i;
}

function invalidResult(cell: number, radius: number, bounds: AuditRect, message: string): WalkAuditResult {
  return {
    ok: false,
    cell,
    radius,
    bounds,
    cols: 0,
    rows: 0,
    freeCells: 0,
    reachableCells: 0,
    pathDistance: null,
    startBlocked: true,
    exitReachable: false,
    blockedPoints: [],
    unreachablePoints: [],
    escapedInterior: false,
    issues: [{ code: "invalid-bounds", message }],
  };
}

function clamp(value: number, min: number, max: number): number {
  return Math.min(max, Math.max(min, value));
}

function clampInt(value: number, min: number, max: number): number {
  return Math.min(max, Math.max(min, value));
}

/**
 * 格内分间：在一块矩形格网里切出房间，并给出隔墙边与门的位置。
 *
 * 「前排走廊 + BSP 分间」：
 * - 先把最前一排格切成走廊（入口门直接开在走廊上），后排再 BSP，房间进深才不会
 *   只剩 3 m（"一排储物格"读起来不像房子）；
 * - 切分优先选"切完两半都 ≥ 2 格"的轴，并按长边优先、少量概率翻到短边制造差异；
 * - **每一对相邻房间只开一扇门**（取接触边中段那跨），其余接触边给实心隔墙。
 *   矩形切分得到的房间邻接图必连通，所以连通性由构造保证，不需要再跑 BFS。
 *
 * 纯计算：只吃格尺寸与一条随机流，不认房间用途、不碰 THREE，也不决定用哪个模型。
 * 返回的 `rooms` 顺序 = 切分顺序（随机流的消费顺序），`id` 则按格坐标排序编号——
 * 调用方若要在切分之后按房间抽内容，必须沿用返回顺序，否则同一 seed 会换内容。
 */

export interface GridCells {
  readonly w: number;
  readonly d: number;
}

export interface GridRoom {
  readonly id: string;
  /** 格坐标（左下角，0 起）。 */
  readonly x: number;
  readonly z: number;
  readonly w: number;
  readonly d: number;
}

export interface GridPartitionEdge {
  /** `"v"` = 墙沿 v 延伸、位于 u 的第 i 条格线；`"u"` = 墙沿 u 延伸、位于 v 的第 j 条格线。 */
  readonly axis: "u" | "v";
  readonly i: number;
  readonly j: number;
  readonly door: boolean;
  readonly roomA: string;
  readonly roomB: string;
}

export interface GridPartitionPlan {
  readonly rooms: readonly GridRoom[];
  readonly edges: readonly GridPartitionEdge[];
}

export interface GridPartitionOptions {
  readonly cells: GridCells;
  readonly rng: () => number;
  /** 前排走廊进深（格），默认 1；0 = 不切走廊。 */
  readonly corridorDepth?: number;
  /**
   * 房间总数（含走廊）：默认下界 2、上界 4、每 `areaPerRoom` 格面积出一间。
   * 面积越大房间越多，但每间至少 1 格（3×3 m）。
   */
  readonly roomCount?: {
    readonly min?: number;
    readonly max?: number;
    readonly areaPerRoom?: number;
  };
  /** 切分时翻到短边的概率，默认 0.25。 */
  readonly flipChance?: number;
}

interface Rect {
  x: number;
  z: number;
  w: number;
  d: number;
}

function areaOf(rect: Rect): number {
  return rect.w * rect.d;
}

/**
 * 切一刀：优先切"切完两半都 ≥2 格"的轴（避免切出一排 3 m 深的浅房间），
 * 没有这种轴时退到 ≥1 格；再按长边优先、`flipChance` 概率翻到短边制造差异。
 */
function splitRect(rect: Rect, rng: () => number, flipChance: number): [Rect, Rect] | null {
  const candidates = [
    { alongW: true, span: rect.w },
    { alongW: false, span: rect.d },
  ];
  const roomy = candidates.filter((candidate) => candidate.span >= 4);
  const pool = roomy.length > 0 ? roomy : candidates.filter((candidate) => candidate.span >= 2);
  if (pool.length === 0) return null;

  const preferW = rect.w >= rect.d;
  const primary = pool.find((candidate) => candidate.alongW === preferW);
  const other = pool.find((candidate) => candidate.alongW !== preferW);
  // 只有两条轴都在候选池里时才有"翻不翻短边"这一问，也只在这时消耗一次随机数；
  // 首选轴不在池里（它太窄）就直接走另一条，不抽签——少抽一次会让后面的切分与用途全错位。
  // 判定写成 `roll < 1 - flipChance`（默认 0.25 即 `roll < 0.75` 取长边），
  // 拿反了同一 roll 值会落到短边，已有场景整片换布局。
  const alongW = primary && (other ? rng() < 1 - flipChance : true) ? primary.alongW : other!.alongW;
  const span = alongW ? rect.w : rect.d;
  const cut = Math.floor(span / 2);
  if (alongW) {
    return [
      { x: rect.x, z: rect.z, w: cut, d: rect.d },
      { x: rect.x + cut, z: rect.z, w: rect.w - cut, d: rect.d },
    ];
  }
  return [
    { x: rect.x, z: rect.z, w: rect.w, d: cut },
    { x: rect.x, z: rect.z + cut, w: rect.w, d: rect.d - cut },
  ];
}

export function partitionGrid(options: GridPartitionOptions): GridPartitionPlan {
  const cells = options.cells;
  const corridorDepth = options.corridorDepth ?? 1;
  const minRooms = options.roomCount?.min ?? 2;
  const maxRooms = options.roomCount?.max ?? 4;
  const areaPerRoom = options.roomCount?.areaPerRoom ?? 3;
  const flipChance = options.flipChance ?? 0.25;
  const target = Math.max(minRooms, Math.min(maxRooms, Math.ceil((cells.w * cells.d) / areaPerRoom)));

  // `created` 保留切分顺序（走廊在前、其余按 pending 顺序），房间内容按这个顺序抽。
  const created: { rect: Rect; corridor: boolean }[] = [];
  let block: Rect = { x: 0, z: 0, w: cells.w, d: cells.d };
  // 走廊条件：进深方向要留得下"走廊 + 至少一排房间"，即 `corridorDepth + 1`。
  //
  // 以前写的是 `+ 2`（走廊 + 两排房间），结果 2 格深的楼体**一整栋没有走廊**：
  // 体量算子把 4×2 的地块切成 4×1/3×1 之后，绝大多数楼都落在 d = 2 这一档，
  // 于是"走廊"这个 program 在实际场景里从来不出现，内饰只能在屋里空摆。
  // 只留一排 3 m 深的房间不是缺陷而是这类临建的标准剖面（走廊一侧开门、房间贴外墙采光），
  // 所以判据放到 `+ 1`：有进深就切走廊，切不出来才退化成通间。
  if (corridorDepth > 0 && cells.d >= corridorDepth + 1) {
    created.push({ rect: { x: 0, z: 0, w: cells.w, d: corridorDepth }, corridor: true });
    block = { x: 0, z: corridorDepth, w: cells.w, d: cells.d - corridorDepth };
  }

  const pending: Rect[] = [block];
  while (created.length + pending.length < target) {
    // 切面积最大的那一块：切完的房间尺寸更均匀，不会出现 1 格宽 + 一大间。
    pending.sort((a, b) => areaOf(b) - areaOf(a));
    const rect = pending[0]!;
    const split = splitRect(rect, options.rng, flipChance);
    if (!split) break;
    pending.splice(0, 1, ...split);
  }
  for (const rect of pending) created.push({ rect, corridor: false });

  // 房间编号：走廊固定 `c0`，其余按格坐标从下到上、从左到右。
  const ordered = created.slice().sort((a, b) => a.rect.z - b.rect.z || a.rect.x - b.rect.x);
  const idByRect = new Map<Rect, string>();
  ordered.forEach((item, index) => {
    idByRect.set(item.rect, item.corridor ? "c0" : `r${index}`);
  });
  const rooms: GridRoom[] = created.map((item) => ({
    id: idByRect.get(item.rect)!,
    x: item.rect.x,
    z: item.rect.z,
    w: item.rect.w,
    d: item.rect.d,
  }));

  // 格 → 房间 id 的位图（按编号后的顺序铺，和编号同源）。
  const cellRoom: string[][] = Array.from({ length: cells.d }, () => new Array<string>(cells.w).fill(""));
  for (const room of rooms) {
    for (let z = room.z; z < room.z + room.d; z++) {
      for (let x = room.x; x < room.x + room.w; x++) cellRoom[z]![x] = room.id;
    }
  }

  // 收集相邻但不同房间的格边；同一对房间可能有多条接触边。
  const edges: GridPartitionEdge[] = [];
  for (let z = 0; z < cells.d; z++) {
    for (let x = 0; x < cells.w; x++) {
      const here = cellRoom[z]![x]!;
      if (x + 1 < cells.w && cellRoom[z]![x + 1] !== here) {
        edges.push({ axis: "v", i: x, j: z, door: false, roomA: here, roomB: cellRoom[z]![x + 1]! });
      }
      if (z + 1 < cells.d && cellRoom[z + 1]![x] !== here) {
        edges.push({ axis: "u", i: x, j: z, door: false, roomA: here, roomB: cellRoom[z + 1]![x]! });
      }
    }
  }

  // 每对房间只留一扇门：取接触边序列的中间那条（门尽量开在墙中段，不贴角）。
  const byPair = new Map<string, GridPartitionEdge[]>();
  for (const edge of edges) {
    const key = [edge.roomA, edge.roomB].sort().join("|");
    const list = byPair.get(key) ?? [];
    list.push(edge);
    byPair.set(key, list);
  }
  const doorEdges = new Set<GridPartitionEdge>();
  for (const list of byPair.values()) {
    const mid = list.slice().sort((a, b) => a.i - b.i || a.j - b.j)[Math.floor(list.length / 2)];
    if (mid) doorEdges.add(mid);
  }

  return {
    rooms,
    edges: edges.map((edge) => ({ ...edge, door: doorEdges.has(edge) })),
  };
}

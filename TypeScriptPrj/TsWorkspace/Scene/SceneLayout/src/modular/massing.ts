/**
 * 体量契约：把"一栋楼"描述成**格块集合**，而不是"一栋楼 = 一个矩形"。
 *
 * 为什么要有这一层：外壳语法只能出"单层矩形 + 平顶 + 女儿墙"，因为计划里根本没有
 * 描述"这栋楼缺一角 / 多一跨"的语言。加一个 `notch`（挖角）、一个 `annex`（贴边加建）
 * 都要改出件器；改三处就分叉成三套语法。这里把"体量"抽成数据：
 *
 * - `MassingSpec`：包围格网（`cells`）+ 一组算子（`ops`），可序列化、与随机无关；
 * - `planMassing()`：纯函数，算子在格网上做加减，输出**轴对齐格块**（`MassingBlock`）；
 * - 消费端只需要两张表：`occupancy`（哪些格被占）与 `edgeOpen`（某格的某侧是否朝外）。
 *
 * 出件器据此逐格出墙：**朝外的面才有墙**，共享面留空（由隔墙/房间切分管），
 * 于是 L 形、凹口、双块拼接都是同一套代码，不需要"每种形状一套语法"。
 *
 * 纯函数、零 THREE、零随机：同一份 spec 永远解出同一组格块。
 */

/** 包围格网（格数）。与 `LayoutGridView` 同口径：1 格 = 一个墙模块的宽度。 */
export interface MassingCells {
  readonly w: number;
  readonly d: number;
}

/** 格块：以"格"为单位，原点在包围盒左下角（`u` 向 w、`v` 向 d）。 */
export interface MassingRect {
  readonly u0: number;
  readonly v0: number;
  readonly w: number;
  readonly d: number;
}

export type MassingRole = 'mass' | 'annex';

export interface MassingBlock extends MassingRect {
  readonly id: string;
  readonly role: MassingRole;
}

export interface MassingLayout {
  readonly cells: MassingCells;
  readonly blocks: readonly MassingBlock[];
}

export type MassingCorner = 'sw' | 'se' | 'nw' | 'ne';
export type MassingSide = 's' | 'n' | 'w' | 'e';

/**
 * 体量算子。
 *
 * - `notch`：从围合体上切掉一个角块（凹口/内院/装卸位）。切完自动做矩形分解，
 *   保证输出仍是格块——出件器不需要认识"L 形"这种形状。
 * - `annex`：在某一侧贴一块加建体（附属棚/连廊/楼梯间）。`offset` 是沿该侧方向的起格。
 *   框架**不判能不能装下**（那取决于地块余量，是产品知识）：装不下就别给这个算子，
 *   由 `massingFit` 在出件前统一核一次。
 * - `setback`：预留（多层收进），当前出件器单层，参与判据但不产生格块。
 */
export type MassingOp =
  | { readonly kind: 'notch'; readonly corner: MassingCorner; readonly w: number; readonly d: number; readonly id?: string }
  | {
      readonly kind: 'annex';
      readonly side: MassingSide;
      readonly w: number;
      readonly d: number;
      readonly offset?: number;
      readonly id?: string;
    }
  | { readonly kind: 'setback'; readonly cells: number };

export interface MassingSpec {
  readonly cells: MassingCells;
  readonly ops?: readonly MassingOp[];
}

/** 格坐标 → 稳定键（占据表与边判定共用，避免两处各拼一次字符串）。 */
export function massingKey(u: number, v: number): string {
  return `${u},${v}`;
}

/** 空布局：只有主体一个格块。 */
export function rectMassing(cells: MassingCells): MassingLayout {
  return { cells, blocks: [{ id: 'main', role: 'mass', u0: 0, v0: 0, w: cells.w, d: cells.d }] };
}

/**
 * 从一块矩形里切掉一个角块，返回仍为矩形的分解结果（0–2 块）。
 *
 * 只做"切一刀"：角块贴住哪条边，就沿另一轴切。切完的每一块都还是矩形，
 * 下游（墙/屋面/楼板/铺装）继续按矩形处理——这是"不发明新形状"的关键。
 */
export function subtractCorner(rect: MassingRect, cut: MassingRect): MassingRect[] {
  const x0 = Math.max(rect.u0, cut.u0);
  const x1 = Math.min(rect.u0 + rect.w, cut.u0 + cut.w);
  const z0 = Math.max(rect.v0, cut.v0);
  const z1 = Math.min(rect.v0 + rect.d, cut.v0 + cut.d);
  if (x1 <= x0 || z1 <= z0) return [rect]; // 不相交

  const left = x0 - rect.u0;
  const right = rect.u0 + rect.w - x1;
  const bottom = z0 - rect.v0;
  const top = rect.v0 + rect.d - z1;
  // 贴边（某一侧余量为 0）→ 一刀切成两块。
  if (left === 0) return [{ u0: x1, v0: rect.v0, w: right, d: rect.d }];
  if (right === 0) return [{ u0: rect.u0, v0: rect.v0, w: left, d: rect.d }];
  if (bottom === 0) return [{ u0: rect.u0, v0: z1, w: rect.w, d: top }];
  if (top === 0) return [{ u0: rect.u0, v0: rect.v0, w: rect.w, d: bottom }];

  // 内切（四边都不贴）→ 沿余量小的轴切一刀，剩两块矩形。
  if (left <= right) {
    return [
      { u0: rect.u0, v0: rect.v0, w: left, d: rect.d },
      { u0: x1, v0: rect.v0, w: right, d: rect.d },
    ].filter((piece) => piece.w > 0 && piece.d > 0);
  }
  return [
    { u0: rect.u0, v0: rect.v0, w: rect.w, d: bottom },
    { u0: rect.u0, v0: z1, w: rect.w, d: top },
  ].filter((piece) => piece.w > 0 && piece.d > 0);
}

/** 角 → 该角上的切块矩形（`w`/`d` 是切块的格数，超界自动夹到格网内）。 */
export function cornerCut(cells: MassingCells, corner: MassingCorner, w: number, d: number): MassingRect {
  const cw = Math.max(1, Math.min(cells.w - 1, Math.round(w)));
  const cd = Math.max(1, Math.min(cells.d - 1, Math.round(d)));
  const u0 = corner === 'sw' || corner === 'nw' ? 0 : cells.w - cw;
  const v0 = corner === 'sw' || corner === 'se' ? 0 : cells.d - cd;
  return { u0, v0, w: cw, d: cd };
}

/**
 * 展开体量：先切凹口（可能把主体分成多块），再贴加建。
 *
 * 约束都按"能装下就装，装不下就跳过"处理，不抛错——体量是产品侧的取舍，
 * 框架只负责把它变成格块。
 */
export function planMassing(spec: MassingSpec): MassingLayout {
  const cells = spec.cells;
  let blocks: MassingBlock[] = [{ id: 'main', role: 'mass', u0: 0, v0: 0, w: cells.w, d: cells.d }];

  for (const [index, op] of (spec.ops ?? []).entries()) {
    if (op.kind === 'setback') continue;
    if (op.kind === 'notch') {
      const cut = cornerCut(cells, op.corner, op.w, op.d);
      const next: MassingBlock[] = [];
      for (const block of blocks) {
        for (const piece of subtractCorner(block, cut)) next.push({ ...piece, id: block.id, role: block.role });
      }
      blocks = next;
    } else {
      const rect = annexRect(cells, op.side, op.w, op.d, op.offset ?? 0);
      if (rect.w <= 0 || rect.d <= 0) continue;
      if (blocks.some((block) => rectanglesOverlap(block, rect))) continue;
      blocks.push({ id: op.id ?? `annex${index}`, role: 'annex', ...rect });
    }
  }

  // id 去重：切完之后主体可能不止一块，统一按"主体/加建 + 序号"重编，保证稳定可读。
  const seen = new Map<string, number>();
  blocks = blocks.map((block) => {
    const prefix = block.role === 'annex' ? 'annex' : 'mass';
    const n = seen.get(prefix) ?? 0;
    seen.set(prefix, n + 1);
    return { ...block, id: `${prefix}${n}` };
  });

  return { cells, blocks };
}

/** 加建体贴在该侧的格矩形（可越出包围盒：越界的部分由产品侧 `massingFit` 判掉）。 */
export function annexRect(
  cells: MassingCells,
  side: MassingSide,
  w: number,
  d: number,
  offset: number,
): MassingRect {
  const bw = Math.max(1, Math.round(w));
  const bd = Math.max(1, Math.round(d));
  const off = Math.max(-64, Math.round(offset));
  switch (side) {
    case 's':
      return { u0: off, v0: -bd, w: bw, d: bd };
    case 'n':
      return { u0: off, v0: cells.d, w: bw, d: bd };
    case 'w':
      return { u0: -bw, v0: off, w: bw, d: bd };
    case 'e':
      return { u0: cells.w, v0: off, w: bw, d: bd };
  }
}

export function rectanglesOverlap(a: MassingRect, b: MassingRect): boolean {
  return a.u0 < b.u0 + b.w && b.u0 < a.u0 + a.w && a.v0 < b.v0 + b.d && b.v0 < a.v0 + a.d;
}

/** 占据表：哪些格属于这栋楼（多块共享的格只算一次）。 */
export function massingOccupancy(layout: MassingLayout): Set<string> {
  const occupied = new Set<string>();
  for (const block of layout.blocks) {
    for (let u = block.u0; u < block.u0 + block.w; u++) {
      for (let v = block.v0; v < block.v0 + block.d; v++) occupied.add(massingKey(u, v));
    }
  }
  return occupied;
}

/** 某格的某侧是否朝外（外侧那格不被任何块占据）。出件器据此决定"这面要不要出墙"。 */
export function edgeOpen(
  occupied: ReadonlySet<string>,
  u: number,
  v: number,
  side: MassingSide,
): boolean {
  switch (side) {
    case 's':
      return !occupied.has(massingKey(u, v - 1));
    case 'n':
      return !occupied.has(massingKey(u, v + 1));
    case 'w':
      return !occupied.has(massingKey(u - 1, v));
    case 'e':
      return !occupied.has(massingKey(u + 1, v));
  }
}

/** 整栋楼的包围格网（含越界的加建块）。 */
export function massingBounds(layout: MassingLayout): MassingRect {
  let u0 = Infinity;
  let v0 = Infinity;
  let u1 = -Infinity;
  let v1 = -Infinity;
  for (const block of layout.blocks) {
    u0 = Math.min(u0, block.u0);
    v0 = Math.min(v0, block.v0);
    u1 = Math.max(u1, block.u0 + block.w);
    v1 = Math.max(v1, block.v0 + block.d);
  }
  if (!Number.isFinite(u0)) return { u0: 0, v0: 0, w: 0, d: 0 };
  return { u0, v0, w: u1 - u0, d: v1 - v0 };
}

/**
 * 出件前的一致性核验：块之间不许重叠，格数必须为正。
 *
 * 这是"体量"这一层的唯一断言，产品门禁直接读它——体量错了，后面的墙/板/屋全错，
 * 但错误会表现成"少了一面墙"这种离现象很远的样子，必须在这里当场判掉。
 */
export function massingIssues(layout: MassingLayout): { block?: string; message: string }[] {
  const issues: { block?: string; message: string }[] = [];
  if (layout.blocks.length === 0) issues.push({ message: '体量为空：至少要有一块主体' });
  for (const block of layout.blocks) {
    if (block.w <= 0 || block.d <= 0) {
      issues.push({ block: block.id, message: `格块 ${block.id} 尺寸非正（${block.w}×${block.d}）` });
    }
  }
  for (let i = 0; i < layout.blocks.length; i++) {
    for (let j = i + 1; j < layout.blocks.length; j++) {
      const a = layout.blocks[i]!;
      const b = layout.blocks[j]!;
      if (rectanglesOverlap(a, b)) {
        issues.push({ block: b.id, message: `格块 ${a.id} 与 ${b.id} 重叠` });
      }
    }
  }
  return issues;
}
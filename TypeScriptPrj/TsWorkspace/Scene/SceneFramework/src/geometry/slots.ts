/**
 * 面组 → 材质槽映射 —— 引擎无关纯计算协议。
 *
 * 一个网格可按面组分到多个材质槽（如面板主面槽、棱边槽、内衬槽）。本模块把三角形
 * 按规则分到槽位，输出每槽的三角索引；适配器据此拆成多个 primitive，写端按槽引用
 * 材质。规则只做确定性分组，不创建材质、不碰 THREE。
 */

export interface SlotRule {
  /** 目标槽位 id。 */
  readonly slot: string;
  /** 命中该槽的顶点标签集合；三角三个顶点中任一带标签即归入。 */
  readonly vertexTags?: readonly string[];
  /** 命中该槽的法线方向（点积 ≥ threshold 视为朝向该槽）。 */
  readonly normalAligned?: readonly [readonly [number, number, number], number];
}

export interface SlotGroup {
  readonly slot: string;
  /** 每组三个顶点索引（扁平三角列表）。 */
  readonly triangles: readonly number[];
}

export interface SlotAssignment {
  readonly groups: readonly SlotGroup[];
  /** 槽位数量（含默认槽）。 */
  readonly slotCount: number;
}

/**
 * 把索引网格按规则分到材质槽。
 *
 * @param indices 三角形索引（每 3 个一组）。
 * @param rules   分组规则；靠前的规则优先命中。
 * @param vertexTags 每个顶点的标签（与顶点一一对应），可选。
 * @param normals  每顶点法线（xyz），朝向规则用，可选。
 * @param defaultSlot 未命中任何规则时的槽位 id。
 */
export function assignSlots(
  indices: ArrayLike<number>,
  rules: readonly SlotRule[],
  vertexTags?: readonly string[],
  normals?: ArrayLike<number>,
  defaultSlot = "default",
): SlotAssignment {
  const bySlot = new Map<string, number[]>();
  const push = (slot: string, tri: readonly [number, number, number]): void => {
    const list = bySlot.get(slot);
    if (list) list.push(tri[0], tri[1], tri[2]);
    else bySlot.set(slot, [tri[0], tri[1], tri[2]]);
  };

  for (let i = 0; i + 2 < indices.length; i += 3) {
    const tri: [number, number, number] = [indices[i] as number, indices[i + 1] as number, indices[i + 2] as number];
    let assigned: string | undefined;

    for (const rule of rules) {
      if (matchesRule(rule, tri, vertexTags, normals)) {
        assigned = rule.slot;
        break;
      }
    }
    push(assigned ?? defaultSlot, tri);
  }

  const groups: SlotGroup[] = [...bySlot.entries()].map(([slot, triangles]) => ({ slot, triangles }));
  return { groups, slotCount: groups.length };
}

function matchesRule(
  rule: SlotRule,
  tri: readonly [number, number, number],
  vertexTags?: readonly string[],
  normals?: ArrayLike<number>,
): boolean {
  if (rule.vertexTags && vertexTags) {
    const tags = new Set(rule.vertexTags);
    if (tri.some((v) => tags.has(vertexTags[v] ?? ""))) return true;
  }
  if (rule.normalAligned && normals) {
    const [dir, threshold] = rule.normalAligned;
    // 三角法线取三顶点平均法线。
    let nx = 0;
    let ny = 0;
    let nz = 0;
    for (const v of tri) {
      nx += normals[v * 3] ?? 0;
      ny += normals[v * 3 + 1] ?? 0;
      nz += normals[v * 3 + 2] ?? 0;
    }
    const length = Math.hypot(nx, ny, nz) || 1;
    nx /= length; ny /= length; nz /= length;
    if (nx * dir[0] + ny * dir[1] + nz * dir[2] >= threshold) return true;
  }
  return false;
}

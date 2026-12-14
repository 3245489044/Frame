/**
 * 外壳板片：把 `LayoutGroup.shell` 变成可以直接堆盒子的矩形面板。
 *
 * 为什么单独一层：外墙有墙段节点（有厚度、有碰撞），但**屋顶和女儿墙没有对应墙段**——
 * 它们不是墙，是覆盖组并集的一层板。每个产品自己算一遍的结果就是"屋顶位置各算各的、
 * 女儿墙厚度各写各的"，所以这里给一份唯一口径，只产出数据（矩形 + 高度 + 厚度），
 * 不含 THREE，不建几何，产品拿去做 mesh 或碰撞都行。
 *
 * 口径：
 * - 组并集外接矩形做**屋顶板**：`min/max` 米制，`y` = 顶面下沿（即女儿墙起点）。
 * - 女儿墙绕外接矩形一周，四条板分别落在四条边上，内沿与屋顶外沿齐平。
 * - 坡屋顶（gable/shed）不在这里展开成三角形：`rise` 原样带回，几何朝向是艺术决定。
 */

import type { LayoutGroup, LayoutPlan, LayoutRect, LayoutRoofSpec } from "../plan.js";
import { planRoof } from "../roof/planner.js";

export interface ShellPanel {
  readonly id: string;
  readonly groupId: string;
  /** roof = 屋顶板；slab = 中间层楼板；parapet = 女儿墙的一条边。 */
  readonly kind: "roof" | "slab" | "parapet";
  /** 平面范围（米）。 */
  readonly rect: LayoutRect;
  /** 板中心高度（米）。 */
  readonly y: number;
  /** 板厚（米）。 */
  readonly thickness: number;
  /** 板高（米）；roof 的板高等于厚度，parapet 等于女儿墙高度。 */
  readonly height: number;
  /** 女儿墙所在边；roof 为 undefined。 */
  readonly side?: "west" | "east" | "north" | "south";
}

export interface ShellFrameOptions {
  /** 屋顶板厚，默认 0.35。 */
  roofThickness?: number;
  /** 女儿墙厚度，默认 0.3。 */
  parapetThickness?: number;
  /** 女儿墙高度覆盖（米）；缺省取 `shell.roof.parapet`。 */
  parapetHeight?: number;
  /** 屋顶外沿相对组并集的额外挑檐（米），默认 0.4；女儿墙跟着外沿走。 */
  overhang?: number;
}

export interface ShellFrame {
  readonly panels: readonly ShellPanel[];
  /** 参与组（有 shell 且并集非空）的 id；用于审计"哪些楼没出壳"。 */
  readonly groups: readonly string[];
}

/** 组并集 → 世界矩形（米）。 */
export function groupRectWorld(group: LayoutGroup, cell: number): LayoutRect | undefined {
  if (group.footprint.length === 0) return undefined;
  let minX = Infinity;
  let minZ = Infinity;
  let maxX = -Infinity;
  let maxZ = -Infinity;
  for (const g of group.footprint) {
    minX = Math.min(minX, g.x * cell);
    minZ = Math.min(minZ, g.z * cell);
    maxX = Math.max(maxX, (g.x + g.w) * cell);
    maxZ = Math.max(maxZ, (g.z + g.d) * cell);
  }
  return { min: { x: minX, z: minZ }, max: { x: maxX, z: maxZ } };
}

export function buildShellFrame(plan: LayoutPlan, options: ShellFrameOptions = {}): ShellFrame {
  const roofThickness = options.roofThickness ?? 0.35;
  const parapetThickness = options.parapetThickness ?? 0.3;
  const overhang = options.overhang ?? 0.4;
  const panels: ShellPanel[] = [];
  const groups: string[] = [];

  for (const group of plan.groups ?? []) {
    const shell = group.shell;
    if (!shell) continue;
    const base = groupRectWorld(group, plan.grid.cell);
    if (!base) continue;
    groups.push(group.id);

    const top = shellTop(plan, group, shell.height);
    // 墙外皮围合矩形（不含出檐）；出檐由屋顶规格/规划器统一给出。
    const bodyRect: LayoutRect = {
      min: { x: base.min.x, z: base.min.z },
      max: { x: base.max.x, z: base.max.z },
    };
    const roofOverhang = shell.roof.overhang ?? overhang;
    const rect: LayoutRect = {
      min: { x: base.min.x - roofOverhang, z: base.min.z - roofOverhang },
      max: { x: base.max.x + roofOverhang, z: base.max.z + roofOverhang },
    };

    // 多楼层：下面几层的外壳顶是**楼板**，不是屋顶——不出女儿墙、不挑檐。
    // 只有最顶层（或单层建筑的唯一一层）才按 `shell.roof` 出屋顶与女儿墙。
    const topLevel = (plan.floors?.length ?? 1) - 1;
    const isTop = (group.level ?? 0) >= topLevel;
    if (!isTop) {
      const slabRect: LayoutRect = {
        min: { x: base.min.x, z: base.min.z },
        max: { x: base.max.x, z: base.max.z },
      };
      panels.push({
        id: `slab.${group.id}`,
        groupId: group.id,
        kind: "slab",
        rect: slabRect,
        y: top - roofThickness / 2,
        thickness: roofThickness,
        height: roofThickness,
      });
      continue;
    }

    // 坡顶（gable/shed/hip）由规划器展开成脊线 + 坡面；flat/none 仍出水平顶板。
    const roofPlan = planRoof(group.id, bodyRect, top, shell.roof);
    const isPitched = shell.roof.style !== "flat" && shell.roof.style !== "none";

    if (isPitched) {
      // 每片坡面一片板；板高取坡厚，檐口标高落在墙顶。坡面几何见 RoofPlan.slopes。
      for (const slope of roofPlan.slopes) {
        panels.push({
          id: `roof.${group.id}.${slope.side}`,
          groupId: group.id,
          kind: "roof",
          rect,
          y: roofPlan.eaveY,
          thickness: roofThickness,
          height: roofThickness,
          side: slope.side,
        });
      }
    } else {
      panels.push({
        id: `roof.${group.id}`,
        groupId: group.id,
        kind: "roof",
        rect,
        y: top - roofThickness / 2,
        thickness: roofThickness,
        height: roofThickness,
      });
    }

    const height = parapetHeightOf(shell.roof, options.parapetHeight) ?? 0;
    if (height <= 0) continue;
    const thickness = parapetThickness;
    const y = top + height / 2;
    const sides: readonly { side: "west" | "east" | "north" | "south"; rect: LayoutRect }[] = [
      {
        side: "west",
        rect: { min: { x: rect.min.x, z: rect.min.z }, max: { x: rect.min.x + thickness, z: rect.max.z } },
      },
      {
        side: "east",
        rect: { min: { x: rect.max.x - thickness, z: rect.min.z }, max: { x: rect.max.x, z: rect.max.z } },
      },
      {
        side: "north",
        rect: {
          min: { x: rect.min.x + thickness, z: rect.min.z },
          max: { x: rect.max.x - thickness, z: rect.min.z + thickness },
        },
      },
      {
        side: "south",
        rect: {
          min: { x: rect.min.x + thickness, z: rect.max.z - thickness },
          max: { x: rect.max.x - thickness, z: rect.max.z },
        },
      },
    ];
    for (const item of sides) {
      panels.push({
        id: `parapet.${group.id}.${item.side}`,
        groupId: group.id,
        kind: "parapet",
        rect: item.rect,
        y,
        thickness,
        height,
        side: item.side,
      });
    }
  }

  return { panels, groups };
}

/** 女儿墙高度：显式覆盖 > 规格 > 无（0）。`style: "none"` 视为无屋顶也不挡人。 */
function parapetHeightOf(roof: LayoutRoofSpec, override?: number): number | undefined {
  if (override !== undefined) return override;
  return roof.parapet;
}

/**
 * 外壳顶面 = 同组立面墙的**最高墙基** + 外壳高度。
 *
 * 用的是墙基不是墙顶：`shell.height` 在产品语义里就是"这栋楼从地面起多高"，
 * 立面墙本身可能只是矮墙（3 米），拿墙顶再加高度会得到 12 米——实测踩过。
 * 无立面墙（退化组）时退回 0 起算，让节点仍然可用。
 */
export function shellTop(plan: LayoutPlan, group: LayoutGroup, shellHeight: number): number {
  let base = -Infinity;
  for (const wall of plan.walls) {
    if (wall.role !== "facade" || wall.groupId !== group.id) continue;
    base = Math.max(base, wall.center.y - wall.height / 2);
  }
  return (base === -Infinity ? 0 : base) + shellHeight;
}

/**
 * 屋顶验收：对 {@link RoofPlan} 与外壳板片做结构一致性断言。
 *
 * 过去悬空屋顶、四边出檐失控、坡板穿墙、脊线不闭合、坡顶混用女儿墙这些问题，
 * 框架没有对应门禁，全靠目检兜。这里把可纯计算的结构约束收成审计：
 *
 * - `roof/no-support`：屋面/平台无围合墙、无梁格承托（退化组裸出顶板）；
 * - `roof/overhang-mismatch`：四边出檐量不一致（契约要求四边同一值）；
 * - `roof/slab-penetration`：坡面板穿出墙体/露台（坡面顶点越过墙外皮超容差）；
 * - `roof/ridge-unclosed`：脊线两端未闭合到坡面边界；
 * - `roof/level-conflict`：坡顶风格却挂了女儿墙（语义混用）。
 *
 * 纯函数、零 THREE、零 DOM；容差集中在这一处，不在各消费点写魔法数。
 */

import type { LayoutRect, RoofPlan, RoofSlope } from "../plan.js";

/** 几何容差（米）：超过即判穿透/越界。 */
export const ROOF_TOLERANCE = 0.05;

export type RoofIssueCode =
  | "roof/no-support"
  | "roof/overhang-mismatch"
  | "roof/slab-penetration"
  | "roof/ridge-unclosed"
  | "roof/level-conflict";

export interface RoofIssue {
  readonly code: RoofIssueCode;
  readonly message: string;
  readonly groupId?: string;
}

/** 审计输入：一个组的屋顶方案 + 其墙外皮围合矩形 + 是否有围合承托。 */
export interface RoofAuditInput {
  readonly plan: RoofPlan;
  readonly rect: LayoutRect;
  /** 该组是否有围合立面墙（无立面墙的退化组不应裸出顶板）。 */
  readonly enclosed: boolean;
  /** 规格里声明的女儿墙高度（米）；0 = 无。 */
  readonly parapet: number;
}

/** 出檐量：由坡面檐口边相对墙外皮的外推距离推算；四边应一致。 */
function overhangsOf(plan: RoofPlan, rect: LayoutRect): number[] {
  const out: number[] = [];
  for (const slope of plan.slopes) {
    for (const c of slope.corners) {
      // 檐口低顶点的外推量（脊线高顶点落在中线，不计出檐）。
      if (Math.abs(c.y - plan.eaveY) <= ROOF_TOLERANCE) {
        const dx = Math.max(rect.min.x - c.x, c.x - rect.max.x, 0);
        const dz = Math.max(rect.min.z - c.z, c.z - rect.max.z, 0);
        out.push(Math.max(dx, dz));
      }
    }
  }
  return out;
}

/** 坡面板是否越过墙外皮超容差（穿透检测）。 */
function penetratesWall(slope: RoofSlope, rect: LayoutRect): boolean {
  for (const c of slope.corners) {
    const outside =
      c.x < rect.min.x - ROOF_TOLERANCE ||
      c.x > rect.max.x + ROOF_TOLERANCE ||
      c.z < rect.min.z - ROOF_TOLERANCE ||
      c.z > rect.max.z + ROOF_TOLERANCE;
    if (outside) return true;
  }
  return false;
}

/** 脊线两端是否都闭合到坡面边界：两端各至少被一片坡的高顶点覆盖。 */
function ridgeClosed(plan: RoofPlan): boolean {
  if (plan.slopes.length === 0) return true;
  const [a, b] = plan.ridge;
  const highPoints = plan.slopes.flatMap((slope) =>
    slope.corners.filter((c) => Math.abs(c.y - plan.ridgeY) <= ROOF_TOLERANCE),
  );
  if (highPoints.length === 0) return false;
  const touchesA = highPoints.some((c) => Math.hypot(c.x - a.x, c.z - a.z) <= ROOF_TOLERANCE);
  const touchesB = highPoints.some((c) => Math.hypot(c.x - b.x, c.z - b.z) <= ROOF_TOLERANCE);
  return touchesA && touchesB;
}

/**
 * 审计单个组的屋顶方案，返回问题列表；无问题返回空数组。
 */
export function auditRoof(input: RoofAuditInput): RoofIssue[] {
  const { plan, rect, enclosed, parapet } = input;
  const issues: RoofIssue[] = [];
  const gid = plan.groupId;

  // 1. 无围合承托：退化组裸出顶板/坡顶。
  if (!enclosed && plan.style !== "none") {
    issues.push({
      code: "roof/no-support",
      message: `组 ${gid} 无围合立面墙却出了 ${plan.style} 屋面，屋面无墙/梁承托`,
      groupId: gid,
    });
  }

  // 2. 四边出檐量不一致。
  const oh = overhangsOf(plan, rect);
  if (oh.length >= 2) {
    const spread = Math.max(...oh) - Math.min(...oh);
    if (spread > ROOF_TOLERANCE) {
      issues.push({
        code: "roof/overhang-mismatch",
        message: `组 ${gid} 四边出檐量不一致（极差 ${spread.toFixed(2)}m），契约要求四边同一值`,
        groupId: gid,
      });
    }
  }

  // 3. 坡面板穿墙/穿出露台。
  for (const slope of plan.slopes) {
    if (penetratesWall(slope, rect)) {
      issues.push({
        code: "roof/slab-penetration",
        message: `组 ${gid} ${slope.side} 坡面顶点越过墙外皮超容差，坡板穿墙/穿出露台`,
        groupId: gid,
      });
    }
  }

  // 4. 脊线未闭合。
  if (!ridgeClosed(plan)) {
    issues.push({
      code: "roof/ridge-unclosed",
      message: `组 ${gid} 脊线未闭合到坡面边界，坡面留缝或脊端悬空`,
      groupId: gid,
    });
  }

  // 5. 坡顶混用女儿墙：gable/shed/hip 不应再挂 parapet。
  if (parapet > ROOF_TOLERANCE && plan.style !== "flat") {
    issues.push({
      code: "roof/level-conflict",
      message: `组 ${gid} 是 ${plan.style} 坡顶却挂了 ${parapet.toFixed(2)}m 女儿墙，坡顶与女儿墙语义混用`,
      groupId: gid,
    });
  }

  return issues;
}

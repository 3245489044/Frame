/**
 * 屋顶规划器：把围合矩形 + 屋顶规格展开成脊线、坡面、檐口的纯数据方案。
 *
 * 为什么单独一层：过去外壳板片（shell.ts）对 gable/shed 只回传 `rise`，坡面三角形
 * 不在框架展开，下游各自斜放一块板——一平一陡、板缘插地、四边出檐失控。这里把
 * 坡顶几何收成纯函数：输入围合矩形、檐口标高、屋顶规格，输出确定的脊线与坡面顶点；
 * 烘焙/渲染端只消费这份方案，不再自行算坡面斜率与悬挑。
 *
 * 纪律：零 THREE、零 DOM、零随机；同矩形同规格逐位一致。
 */

import type { Vec3 } from "scene-framework";
import type { LayoutRect, LayoutRoofSpec, RoofPlan, RoofSlope } from "../plan.js";
import { DEFAULT_ROOF_RISE } from "./defaults.js";

/** 缺省四边出檐（米）。 */
export const DEFAULT_ROOF_OVERHANG = 0.4;
/** 缺省坡高（米），仅当规格未给 rise 时兜底；口径见 {@link DEFAULT_ROOF_RISE}。 */
export { DEFAULT_ROOF_RISE };

/** 坡面朝向与脊向的派生关系。 */
type SlopeSide = RoofSlope["side"];

/**
 * 由围合矩形判定脊向：脊平行于长边。
 * 矩形 x 向更长 → 脊沿 x 轴（坡面朝南北）；否则脊沿 z 轴（坡面朝东西）。
 */
export function defaultRidgeAxis(rect: LayoutRect): "x" | "z" {
  const widthX = rect.max.x - rect.min.x;
  const depthZ = rect.max.z - rect.min.z;
  return widthX >= depthZ ? "x" : "z";
}

/** 解出四边出檐量；缺省取 {@link DEFAULT_ROOF_OVERHANG}，保证四边一致。 */
function resolveOverhang(spec: LayoutRoofSpec): number {
  const oh = spec.overhang;
  return oh === undefined || oh < 0 ? DEFAULT_ROOF_OVERHANG : oh;
}

/**
 * 由半跨与坡高算坡度角（度）。`rise` 优先；规格给了 `pitchDeg` 则直接采用。
 * 半跨为 0（退化矩形）时坡度退化为 0，避免除零。
 */
function resolvePitchDeg(spec: LayoutRoofSpec, halfSpan: number): number {
  if (spec.pitchDeg !== undefined) return Math.max(0, spec.pitchDeg);
  if (halfSpan <= 1e-6) return 0;
  const rise = spec.rise > 0 ? spec.rise : DEFAULT_ROOF_RISE;
  return (Math.atan(rise / halfSpan) * 180) / Math.PI;
}

/**
 * 主坡（gable 大坡 / shed 单坡）四点：高边贴脊线，低边落檐口。
 * 脊沿 x → 主坡为 north/south；脊沿 z → 主坡为 east/west。
 */
function mainSlopeCorners(
  side: SlopeSide,
  rect: LayoutRect,
  eaveY: number,
  ridgeY: number,
): Vec3[] {
  const { min, max } = rect;
  const midX = (min.x + max.x) / 2;
  const midZ = (min.z + max.z) / 2;
  switch (side) {
    case "north":
      return [
        { x: min.x, y: ridgeY, z: midZ },
        { x: max.x, y: ridgeY, z: midZ },
        { x: max.x, y: eaveY, z: min.z },
        { x: min.x, y: eaveY, z: min.z },
      ];
    case "south":
      return [
        { x: max.x, y: ridgeY, z: midZ },
        { x: min.x, y: ridgeY, z: midZ },
        { x: min.x, y: eaveY, z: max.z },
        { x: max.x, y: eaveY, z: max.z },
      ];
    case "east":
      return [
        { x: midX, y: ridgeY, z: max.z },
        { x: midX, y: ridgeY, z: min.z },
        { x: max.x, y: eaveY, z: min.z },
        { x: max.x, y: eaveY, z: max.z },
      ];
    case "west":
      return [
        { x: midX, y: ridgeY, z: min.z },
        { x: midX, y: ridgeY, z: max.z },
        { x: min.x, y: eaveY, z: max.z },
        { x: min.x, y: eaveY, z: min.z },
      ];
  }
  // 不可达：SlopeSide 四分支已穷尽。
  const unreachable: never = side;
  throw new Error(`unknown roof slope side: ${String(unreachable)}`);
}

/**
 * 四坡顶端坡三角形：上顶点收敛到脊端，底边落在端檐口角。
 * 脊沿 x → 端坡为 east/west；脊沿 z → 端坡为 north/south。
 */
function hipEndCorners(
  side: SlopeSide,
  rect: LayoutRect,
  eaveY: number,
  ridgeY: number,
): Vec3[] {
  const { min, max } = rect;
  const midX = (min.x + max.x) / 2;
  const midZ = (min.z + max.z) / 2;
  switch (side) {
    case "east":
      // 脊端在 max.x，底角在 max.x 南北檐口。
      return [
        { x: max.x, y: ridgeY, z: midZ },
        { x: max.x, y: eaveY, z: min.z },
        { x: max.x, y: eaveY, z: max.z },
      ];
    case "west":
      return [
        { x: min.x, y: ridgeY, z: midZ },
        { x: min.x, y: eaveY, z: max.z },
        { x: min.x, y: eaveY, z: min.z },
      ];
    case "north":
      return [
        { x: midX, y: ridgeY, z: min.z },
        { x: max.x, y: eaveY, z: min.z },
        { x: min.x, y: eaveY, z: min.z },
      ];
    case "south":
      return [
        { x: midX, y: ridgeY, z: max.z },
        { x: min.x, y: eaveY, z: max.z },
        { x: max.x, y: eaveY, z: max.z },
      ];
  }
  const unreachable: never = side;
  throw new Error(`unknown hip end side: ${String(unreachable)}`);
}

/**
 * 规划一栋楼的屋顶。
 *
 * @param groupId 所属组 id
 * @param rect    墙外皮围合矩形（米，不含出檐）
 * @param eaveY   檐口/墙顶世界标高（米）
 * @param spec    屋顶规格
 */
export function planRoof(
  groupId: string,
  rect: LayoutRect,
  eaveY: number,
  spec: LayoutRoofSpec,
): RoofPlan {
  const overhang = resolveOverhang(spec);
  const style = spec.style;
  const ridgeAxis = spec.ridgeAxis ?? defaultRidgeAxis(rect);

  const widthX = Math.max(1e-6, rect.max.x - rect.min.x);
  const depthZ = Math.max(1e-6, rect.max.z - rect.min.z);
  const halfSpan = ridgeAxis === "x" ? depthZ / 2 : widthX / 2;
  const pitchDeg = resolvePitchDeg(spec, halfSpan);
  const rise = spec.rise > 0 ? spec.rise : style === "flat" || style === "none" ? 0 : DEFAULT_ROOF_RISE;
  const ridgeY = eaveY + rise;

  const midX = (rect.min.x + rect.max.x) / 2;
  const midZ = (rect.min.z + rect.max.z) / 2;

  // 脊线：沿脊向贯穿矩形中线。
  const ridge: [Vec3, Vec3] =
    ridgeAxis === "x"
      ? [
          { x: rect.min.x, y: ridgeY, z: midZ },
          { x: rect.max.x, y: ridgeY, z: midZ },
        ]
      : [
          { x: midX, y: ridgeY, z: rect.min.z },
          { x: midX, y: ridgeY, z: rect.max.z },
        ];

  const slopes: RoofSlope[] = [];
  if (style === "gable" || style === "hip") {
    const mainSides: SlopeSide[] = ridgeAxis === "x" ? ["north", "south"] : ["east", "west"];
    for (const side of mainSides) {
      slopes.push({ side, corners: mainSlopeCorners(side, rect, eaveY, ridgeY), pitchDeg, halfSpan });
    }
    // 四坡顶在脊向两端再补两片三角形端坡（hip 端坡）。
    if (style === "hip") {
      const endSides: SlopeSide[] = ridgeAxis === "x" ? ["east", "west"] : ["north", "south"];
      const endSpan = ridgeAxis === "x" ? widthX / 2 : depthZ / 2;
      for (const side of endSides) {
        slopes.push({ side, corners: hipEndCorners(side, rect, eaveY, ridgeY), pitchDeg, halfSpan: endSpan });
      }
    }
  } else if (style === "shed") {
    // 单坡：只取朝向下坡的一片；脊沿矩形上沿，檐口沿下沿。
    const side: SlopeSide = ridgeAxis === "x" ? "south" : "east";
    slopes.push({ side, corners: mainSlopeCorners(side, rect, eaveY, ridgeY), pitchDeg, halfSpan });
  }

  return { groupId, style, ridge, slopes, overhang, eaveY, ridgeY };
}

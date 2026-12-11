/**
 * 屋顶几何原语：把 {@link RoofPlan} 展开成可烘焙的结构数据（面板 / 椽条 / 封檐板）。
 *
 * 为什么单独一层：L1 规划器只给脊线、坡面角点、坡角与半跨；真正落网格时还需要
 * 板厚、椽条等距排布、檐口封檐边这些结构参数。过去产品侧各自写板厚、出檐、椽距，
 * 于是一平一陡、板缘插地、檐口失控、多层之间檐口被压。这里把结构口径收成纯函数：
 * 输入确定的 RoofPlan，输出确定的面板几何、椽条斜段与封檐边；烘焙/渲染端只消费，
 * 不再自行算坡角、挑檐与椽距。
 *
 * 纪律：零 THREE、零 DOM、零随机；同一份 RoofPlan 逐位一致。
 */

import type { Vec3 } from "scene-framework";
import type { RoofPlan, RoofSlope } from "../plan.js";

/** 屋面板厚（米）；与中间层楼板厚区分，楼板厚由楼板侧契约持有。 */
export const DEFAULT_ROOF_THICKNESS = 0.12;
/** 椽条沿脊向的中心距（米）；椽条从脊到檐等距排布。 */
export const DEFAULT_RAFTER_SPACING = 0.6;
/** 檐口封檐板竖向高度（米）。 */
export const DEFAULT_FASCIA_HEIGHT = 0.16;
/** 檐口封檐板厚度（米，沿坡面法向）。 */
export const DEFAULT_FASCIA_THICKNESS = 0.06;

/** 坡面朝向。 */
export type RoofSide = RoofSlope["side"];

/** 一片坡面的面板几何：角点、板厚、坡角、绕轴与倾角符号。 */
export interface RoofPanelGeom {
  /** 坡面朝向。 */
  readonly side: RoofSide;
  /** 坡面世界角点（米）；檐口边低、脊线边高。 */
  readonly corners: readonly Vec3[];
  /** 屋面板厚（米）。 */
  readonly thickness: number;
  /** 坡面坡度角（度），正值。 */
  readonly pitchDeg: number;
  /** 坡面水平投影跨距（米，半跨）。 */
  readonly halfSpan: number;
  /** 脊向水平长度（米，不含挑檐）。 */
  readonly ridgeLen: number;
  /** 坡向斜长（米，脊到檐的坡面实长）。 */
  readonly slopeLen: number;
  /** 规范化板片尺寸 `[x 向, 竖向, z 向]`；按 {@link rotAxis} 排好，消费点直填盒子。 */
  readonly size: readonly [number, number, number];
  /** 面板中心（角点均值，米）。 */
  readonly center: Vec3;
  /** 绕哪个轴倾斜：坡朝南北（脊沿 x）绕 x；坡朝东西（脊沿 z）绕 z。 */
  readonly rotAxis: "x" | "z";
  /** 倾角符号 +1 / -1，与 {@link pitchDeg} 组合成实际旋转角；按坡面朝向派生。 */
  readonly tiltSign: 1 | -1;
}

/** 一根椽条：脊端到檐端的斜段，附水平跨距。 */
export interface RoofRafter {
  /** 脊上椽端（米）。 */
  readonly ridge: Vec3;
  /** 檐上椽端（米）。 */
  readonly eave: Vec3;
  /** 水平跨距（米，半跨）。 */
  readonly run: number;
}

/** 一段檐口封檐板：沿檐口低边的横板。 */
export interface RoofFascia {
  /** 檐边起点（米）。 */
  readonly a: Vec3;
  /** 檐边终点（米）。 */
  readonly b: Vec3;
  /** 封檐板沿哪个轴延伸：与脊向一致。 */
  readonly axis: "x" | "z";
  /** 竖向高度（米）。 */
  readonly height: number;
  /** 厚度（米）。 */
  readonly thickness: number;
}

/** 整栋屋顶的展开几何：面板 + 椽条 + 封檐板。 */
export interface RoofGeometry {
  readonly panels: readonly RoofPanelGeom[];
  readonly rafters: readonly RoofRafter[];
  readonly fascia: readonly RoofFascia[];
}

/** 分量线性插值。 */
function lerp(a: Vec3, b: Vec3, t: number): Vec3 {
  return {
    x: a.x + (b.x - a.x) * t,
    y: a.y + (b.y - a.y) * t,
    z: a.z + (b.z - a.z) * t,
  };
}

/** 角点均值（面板中心）。 */
function mid(points: readonly Vec3[]): Vec3 {
  const acc = { x: 0, y: 0, z: 0 };
  for (const p of points) {
    acc.x += p.x;
    acc.y += p.y;
    acc.z += p.z;
  }
  const n = Math.max(1, points.length);
  return { x: acc.x / n, y: acc.y / n, z: acc.z / n };
}

/** 坡面角点分组：四角主坡给脊边两点 + 檐边两点；三角端坡给脊端单点 + 檐边两角。 */
function splitCorners(slope: RoofSlope): { ridge: readonly Vec3[]; eave: readonly Vec3[]; triangle: boolean } {
  const c = slope.corners;
  if (c.length >= 4) return { ridge: [c[0], c[1]], eave: [c[2], c[3]], triangle: false };
  return { ridge: [c[0]], eave: [c[1], c[2]], triangle: true };
}

/** 坡面绕轴：南北坡脊沿 x、坡跨 z → 绕 x；东西坡脊沿 z、坡跨 x → 绕 z。 */
function rotAxisOf(side: RoofSide): "x" | "z" {
  return side === "north" || side === "south" ? "x" : "z";
}

/** 倾角符号：按坡面朝向派生，避免各消费点写散。 */
function tiltSignOf(side: RoofSide): 1 | -1 {
  // north / east 上翻取正，south / west 上翻取负；与既有坡面落地口径一致。
  return side === "north" || side === "east" ? 1 : -1;
}

/** 由一片坡面派生面板几何。 */
export function panelGeom(slope: RoofSlope): RoofPanelGeom {
  const { ridge, eave, triangle } = splitCorners(slope);
  const axis = rotAxisOf(slope.side);
  const rise = Math.max(0, ridge[0].y - eave[0].y);
  const halfSpan = slope.halfSpan;
  const slopeLen = Math.hypot(halfSpan, rise);
  // 四角主坡脊向长取脊边两点距；三角端坡脊向长取檐边两角距（端坡无脊边）。
  const ridgeLen = triangle
    ? Math.hypot(eave[1].x - eave[0].x, eave[1].z - eave[0].z)
    : Math.hypot(ridge[1].x - ridge[0].x, ridge[1].z - ridge[0].z);
  // rotAxis x：脊沿 x，板 [脊向 x, 竖向, 坡向 z]；rotAxis z：脊沿 z，板 [坡向 x, 竖向, 脊向 z]。
  const size: readonly [number, number, number] =
    axis === "x" ? [ridgeLen, DEFAULT_ROOF_THICKNESS, slopeLen] : [slopeLen, DEFAULT_ROOF_THICKNESS, ridgeLen];
  return {
    side: slope.side,
    corners: slope.corners,
    thickness: DEFAULT_ROOF_THICKNESS,
    pitchDeg: Math.max(0, slope.pitchDeg),
    halfSpan,
    ridgeLen,
    slopeLen,
    size,
    center: mid(slope.corners),
    rotAxis: axis,
    tiltSign: tiltSignOf(slope.side),
  };
}

/**
 * 沿脊向等距布椽条。四角主坡：脊边两角到檐边两角逐根对应；三角端坡：从脊端散到两个檐角。
 * 主坡条数按脊长 / 步距四舍五入，两端椽落在脊端与檐角；端坡固定两根斜椽。
 */
export function raftersOf(slope: RoofSlope, spacing: number = DEFAULT_RAFTER_SPACING): RoofRafter[] {
  const { ridge, eave, triangle } = splitCorners(slope);
  // 三角端坡：脊端到两个檐角各一根斜椽。
  if (triangle) {
    return eave.map((e) => ({ ridge: ridge[0], eave: e, run: slope.halfSpan }));
  }
  const [r0, r1] = ridge;
  const [e0, e1] = eave;
  const safe = Math.max(1e-6, spacing);
  const ridgeLen = Math.hypot(r1.x - r0.x, r1.z - r0.z);
  const count = Math.max(1, Math.round(ridgeLen / safe));
  const rafters: RoofRafter[] = [];
  for (let k = 0; k <= count; k += 1) {
    const t = count === 0 ? 0 : k / count;
    rafters.push({ ridge: lerp(r0, r1, t), eave: lerp(e0, e1, t), run: slope.halfSpan });
  }
  return rafters;
}

/** 由一片坡面派生檐口封檐板（檐边低边横板）。 */
export function fasciaOf(slope: RoofSlope): RoofFascia {
  const { eave } = splitCorners(slope);
  return {
    a: eave[0],
    b: eave[1],
    axis: rotAxisOf(slope.side),
    height: DEFAULT_FASCIA_HEIGHT,
    thickness: DEFAULT_FASCIA_THICKNESS,
  };
}

/**
 * 汇总整栋屋顶的展开几何。flat/none 坡面为空，返回空面板/椽条/封檐。
 *
 * @param plan 规划器产出的屋顶方案
 * @param spacing 椽条沿脊向中心距（米），缺省 {@link DEFAULT_RAFTER_SPACING}
 */
export function deriveRoofGeometry(plan: RoofPlan, spacing: number = DEFAULT_RAFTER_SPACING): RoofGeometry {
  const panels: RoofPanelGeom[] = [];
  const rafters: RoofRafter[] = [];
  const fascia: RoofFascia[] = [];
  for (const slope of plan.slopes) {
    panels.push(panelGeom(slope));
    rafters.push(...raftersOf(slope, spacing));
    fascia.push(fasciaOf(slope));
  }
  return { panels, rafters, fascia };
}

/**
 * 2D 轮廓协议（引擎无关纯计算）。
 *
 * 轮廓是挤出（extrude）、拉伸、变截面扫掠共享的截面描述：一个带方向的闭合多边形，
 * 顶点在 XY 平面。圆弧/倒角暂以离散点写入轮廓点列；孔环作为外环的内环列表。
 *
 * 纪律：全部为可 JSON 往返的数据结构，不含函数/类实例；校验函数只输出诊断，
 * 不创建 THREE 对象。适配器（three 层）据此生成 BufferGeometry。
 */

/** 轮廓点：[x, y]。 */
export type ContourPoint = readonly [number, number];

/** 一个闭合环（外环或内环）。 */
export interface ContourRing {
  readonly points: readonly ContourPoint[];
}

/** 2D 轮廓：外环 + 可选内环（孔）。 */
export interface Contour {
  readonly outer: ContourRing;
  readonly holes: readonly ContourRing[];
}

export interface ContourIssue {
  readonly severity: "error" | "warning";
  readonly code: string;
  readonly message: string;
}

import { GEOM_EPS } from "../math/num.js";

const MIN_POINTS = 3;
const EPS = GEOM_EPS;

/** 环的有向面积（鞋带公式）。正值 = 逆时针。 */
export function ringArea(points: readonly ContourPoint[]): number {
  let sum = 0;
  for (let i = 0; i < points.length; i++) {
    const [x1, y1] = points[i] as ContourPoint;
    const [x2, y2] = points[(i + 1) % points.length] as ContourPoint;
    sum += x1 * y2 - x2 * y1;
  }
  return sum / 2;
}

/** 环是否自交（相邻边以外的边两两求交）。O(n²)，轮廓点数受限，够用。 */
function ringSelfIntersects(points: readonly ContourPoint[]): boolean {
  const n = points.length;
  const cross = (ox: number, oy: number, ax: number, ay: number, bx: number, by: number): number =>
    (ax - ox) * (by - oy) - (ay - oy) * (bx - ox);

  const segments: [ContourPoint, ContourPoint][] = [];
  for (let i = 0; i < n; i++) segments.push([points[i] as ContourPoint, points[(i + 1) % n] as ContourPoint]);

  const intersect = (
    a: ContourPoint,
    b: ContourPoint,
    c: ContourPoint,
    d: ContourPoint,
  ): boolean => {
    const d1 = cross(c[0], c[1], d[0], d[1], a[0], a[1]);
    const d2 = cross(c[0], c[1], d[0], d[1], b[0], b[1]);
    const d3 = cross(a[0], a[1], b[0], b[1], c[0], c[1]);
    const d4 = cross(a[0], a[1], b[0], b[1], d[0], d[1]);
    return d1 * d2 < -EPS && d3 * d4 < -EPS;
  };

  for (let i = 0; i < n; i++) {
    for (let j = i + 2; j < n; j++) {
      if (i === 0 && j === n - 1) continue; // 首尾相邻
      if (intersect(segments[i][0], segments[i][1], segments[j][0], segments[j][1])) return true;
    }
  }
  return false;
}

/** 点是否在多边形内（射线法，不含边界）。 */
export function pointInRing(point: ContourPoint, ring: readonly ContourPoint[]): boolean {
  const [px, py] = point;
  let inside = false;
  for (let i = 0, j = ring.length - 1; i < ring.length; j = i++) {
    const [xi, yi] = ring[i] as ContourPoint;
    const [xj, yj] = ring[j] as ContourPoint;
    const intersects = yi > py !== yj > py && px < ((xj - xi) * (py - yi)) / (yj - yi) + xi;
    if (intersects) inside = !inside;
  }
  return inside;
}

/** 校验单个环：点数、有限坐标、非退化、不自交。返回诊断列表。 */
export function validateRing(ring: ContourRing, label: string): ContourIssue[] {
  const issues: ContourIssue[] = [];
  const { points } = ring;
  if (points.length < MIN_POINTS) {
    issues.push({
      severity: "error",
      code: "contour/ring-too-few-points",
      message: `${label} 至少需要 ${MIN_POINTS} 个点，实际 ${points.length}`,
    });
    return issues;
  }
  for (const [x, y] of points) {
    if (!Number.isFinite(x) || !Number.isFinite(y)) {
      issues.push({ severity: "error", code: "contour/coordinate-invalid", message: `${label} 存在非有限坐标` });
      return issues;
    }
  }
  if (Math.abs(ringArea(points)) < EPS) {    issues.push({ severity: "error", code: "contour/ring-degenerate", message: `${label} 面积近零（退化环）` });
  }
  if (ringSelfIntersects(points)) {
    issues.push({ severity: "error", code: "contour/self-intersect", message: `${label} 轮廓自交` });
  }
  return issues;
}

/** 校验完整轮廓：外环、孔环方向、孔必须落在外环内。 */
export function validateContour(contour: Contour): ContourIssue[] {
  const issues: ContourIssue[] = [];
  issues.push(...validateRing(contour.outer, "外环"));

  const outerArea = ringArea(contour.outer.points);
  for (let hole = 0; hole < contour.holes.length; hole++) {
    const ring = contour.holes[hole] as ContourRing;
    issues.push(...validateRing(ring, `孔 ${hole}`));
    const holeArea = ringArea(ring.points);
    // 外环逆时针（正）时孔应顺时针（负）；方向相反仅警告，不阻断。
    if (outerArea !== 0 && Math.sign(holeArea) === Math.sign(outerArea) && Math.abs(holeArea) > EPS) {
      issues.push({
        severity: "warning",
        code: "contour/hole-orientation",
        message: `孔 ${hole} 与外环同向，适配器可能需要翻转` ,
      });
    }
    for (const point of ring.points) {
      if (!pointInRing(point, contour.outer.points)) {
        issues.push({
          severity: "error",
          code: "contour/hole-outside",
          message: `孔 ${hole} 存在落在外环之外的点`,
        });
        break;
      }
    }
  }
  return issues;
}

/** 轮廓包围盒（XY 平面）。 */
export function contourBounds(contour: Contour): { min: ContourPoint; max: ContourPoint } {
  const all = [...contour.outer.points, ...contour.holes.flatMap((hole) => hole.points)];
  let minX = Number.POSITIVE_INFINITY;
  let minY = Number.POSITIVE_INFINITY;
  let maxX = Number.NEGATIVE_INFINITY;
  let maxY = Number.NEGATIVE_INFINITY;
  for (const [x, y] of all) {
    minX = Math.min(minX, x);
    minY = Math.min(minY, y);
    maxX = Math.max(maxX, x);
    maxY = Math.max(maxY, y);
  }
  return { min: [minX, minY], max: [maxX, maxY] };
}

/** 从声明期原始值解析为轮廓点列；非法项返回 null 由上层报错。 */
export function parseContourPoints(value: unknown): ContourPoint[] | null {
  if (!Array.isArray(value)) return null;
  const points: ContourPoint[] = [];
  for (const item of value) {
    if (!Array.isArray(item) || item.length !== 2) return null;
    const [x, y] = item;
    if (typeof x !== "number" || typeof y !== "number" || !Number.isFinite(x) || !Number.isFinite(y)) return null;
    points.push([x, y]);
  }
  return points;
}

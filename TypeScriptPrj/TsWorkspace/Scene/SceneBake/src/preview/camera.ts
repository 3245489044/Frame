/**
 * 规范视图与取景：低分辨率预览的「可复现」前提是相机完全由 AABB 推导，
 * 不允许手动调机位——否则两次渲染无法比较。
 *
 * 取景规则：正交、等比（u/v 同一 scale）、内容居中、8% 边距。
 */

import type { TriSoup } from "./soup.js";

export type ViewName = "iso" | "front" | "top" | "back" | "bottom";

type Vec3 = readonly [number, number, number];

export interface ViewFrame {
  readonly view: ViewName;
  /** 相机朝向（从中心指向相机）。 */
  readonly forward: Vec3;
  readonly right: Vec3;
  readonly up: Vec3;
  readonly center: Vec3;
  /** 正交取景半宽（世界单位），正方形视图 u/v 共用。 */
  readonly scale: number;
}

function normalize(v: Vec3): [number, number, number] {
  const length = Math.hypot(v[0], v[1], v[2]) || 1;
  return [v[0] / length, v[1] / length, v[2] / length];
}

function cross(a: Vec3, b: Vec3): [number, number, number] {
  return [a[1] * b[2] - a[2] * b[1], a[2] * b[0] - a[0] * b[2], a[0] * b[1] - a[1] * b[0]];
}

export function dot3(a: Vec3, b: Vec3): number {
  return a[0] * b[0] + a[1] * b[1] + a[2] * b[2];
}

const DIRECTIONS: Record<ViewName, Vec3> = {
  iso: [1, 0.85, 1],
  front: [0, 0, 1],
  back: [0, 0, -1],
  top: [0, 1, 0.0001],
  bottom: [0, -1, 0.0001],
};

/** top/bottom 不能用世界 Y 轴做参考上方向，否则叉乘退化。 */
const REFERENCE_UP: Record<ViewName, Vec3> = {
  iso: [0, 1, 0],
  front: [0, 1, 0],
  back: [0, 1, 0],
  top: [0, 0, -1],
  bottom: [0, 0, 1],
};

const MARGIN = 1.08;

export function frameView(soup: TriSoup, view: ViewName): ViewFrame {
  const forward = normalize(DIRECTIONS[view]);
  const right = normalize(cross(REFERENCE_UP[view], forward));
  const up = normalize(cross(forward, right));

  const boxCenter: [number, number, number] = [
    (soup.bounds.min[0] + soup.bounds.max[0]) / 2,
    (soup.bounds.min[1] + soup.bounds.max[1]) / 2,
    (soup.bounds.min[2] + soup.bounds.max[2]) / 2,
  ];

  let minU = Number.POSITIVE_INFINITY;
  let maxU = Number.NEGATIVE_INFINITY;
  let minV = Number.POSITIVE_INFINITY;
  let maxV = Number.NEGATIVE_INFINITY;

  const values = soup.positions;
  for (let index = 0; index < values.length; index += 3) {
    const dx = values[index] - boxCenter[0];
    const dy = values[index + 1] - boxCenter[1];
    const dz = values[index + 2] - boxCenter[2];
    const u = right[0] * dx + right[1] * dy + right[2] * dz;
    const v = up[0] * dx + up[1] * dy + up[2] * dz;
    if (u < minU) minU = u;
    if (u > maxU) maxU = u;
    if (v < minV) minV = v;
    if (v > maxV) maxV = v;
  }

  if (!Number.isFinite(minU)) {
    minU = -0.5;
    maxU = 0.5;
    minV = -0.5;
    maxV = 0.5;
  }

  const midU = (minU + maxU) / 2;
  const midV = (minV + maxV) / 2;
  const extent = Math.max(maxU - minU, maxV - minV, 1e-4);
  const scale = (extent / 2) * MARGIN;

  const center: [number, number, number] = [
    boxCenter[0] + right[0] * midU + up[0] * midV,
    boxCenter[1] + right[1] * midU + up[1] * midV,
    boxCenter[2] + right[2] * midU + up[2] * midV,
  ];

  return { view, forward, right, up, center, scale };
}

/** 世界坐标 → 归一化视图坐标（u,v ∈ 0..1），同时给出沿 forward 的深度。 */
export function project(
  frame: ViewFrame,
  x: number,
  y: number,
  z: number,
): { u: number; v: number; depth: number } {
  const dx = x - frame.center[0];
  const dy = y - frame.center[1];
  const dz = z - frame.center[2];
  const u = (frame.right[0] * dx + frame.right[1] * dy + frame.right[2] * dz) / (frame.scale * 2) + 0.5;
  const v = (frame.up[0] * dx + frame.up[1] * dy + frame.up[2] * dz) / (frame.scale * 2) + 0.5;
  const depth = dot3(frame.forward, [dx, dy, dz]);
  return { u, v, depth };
}

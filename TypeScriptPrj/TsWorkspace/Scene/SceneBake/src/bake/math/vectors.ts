/**
 * 三维向量小工具与 Newell 平均法线（纯函数，无几何拓扑假设）。
 *
 * 此前 Newell 法线在 coons / patchLayout / topology 各写一份，退化兜底方向也各写一份。
 * 这里只留一套：闭环 / 开放环共用同一累加器，退化时回退到指定兜底轴。
 */

import * as THREE from "three";
import { EPS_SQ, NEWELL_EPS_SQ } from "./constants.js";

/** 三元组点。 */
export type Point3 = readonly [number, number, number];

/** 向量减法 `out = a - b`，返回 out。 */
export function subInto(a: Point3, b: Point3, out: THREE.Vector3): THREE.Vector3 {
  return out.set(a[0] - b[0], a[1] - b[1], a[2] - b[2]);
}

/** 叉积 `out = u × v`，返回 out。 */
export function crossInto(u: THREE.Vector3, v: THREE.Vector3, out: THREE.Vector3): THREE.Vector3 {
  return out.crossVectors(u, v);
}

/**
 * 归一化兜底：长度平方低于阈值时返回 `fallback` 的克隆，否则返回归一化克隆。
 * 与 frames 历史口径一致，避免各文件自定退化阈值。
 */
export function normalizeOr(value: THREE.Vector3, fallback: THREE.Vector3): THREE.Vector3 {
  if (value.lengthSq() < EPS_SQ) return fallback.clone();
  return value.clone().normalize();
}

/**
 * 把一条环的 Newell 贡献累加进 `n`（就地修改）。
 *
 * @param points 环上的点（顺序绕环）。
 * @param closed 闭环为 true（末点接回首点）；开放环为 false（相邻两两配对）。
 */
export function accumulateRingNewell(points: readonly Point3[], closed: boolean, n: THREE.Vector3): void {
  const count = points.length;
  if (count < 2) return;
  const last = closed ? count - 1 : count - 2;
  for (let i = 0; i <= last; i++) {
    const a = points[i]!;
    const b = points[closed ? (i + 1) % count : i + 1]!;
    n.x += (a[1] - b[1]) * (a[2] + b[2]);
    n.y += (a[2] - b[2]) * (a[0] + b[0]);
    n.z += (a[0] - b[0]) * (a[1] + b[1]);
  }
}

/**
 * 闭环 / 开放环的 Newell 平均法线（对非平面环稳定）。
 * 围出面积平方低于阈值时回退到 `fallback`（缺省 +Z）。
 */
export function newellNormal(
  points: readonly Point3[],
  closed: boolean,
  fallback: THREE.Vector3 = new THREE.Vector3(0, 0, 1),
): THREE.Vector3 {
  const n = new THREE.Vector3();
  accumulateRingNewell(points, closed, n);
  if (n.lengthSq() < NEWELL_EPS_SQ) return fallback.clone();
  return n.normalize();
}

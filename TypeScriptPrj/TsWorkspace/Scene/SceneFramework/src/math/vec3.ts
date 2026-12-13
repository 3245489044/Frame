/**
 * 纯数值向量工具。与 THREE 无关，输出结构可被适配层直接读取。
 */

import { NORMALIZE_EPS } from "./num.js";

export interface Vec3 {
  x: number;
  y: number;
  z: number;
}

/** 声明期允许的向量写法：数字、元组或带可选分量的对象。 */
export type Vec3Input =
  | number
  | readonly [number?, number?, number?]
  | { readonly x?: number; readonly y?: number; readonly z?: number };

export function vec3(x = 0, y = 0, z = 0): Vec3 {
  return { x, y, z };
}

/** 把声明期向量收敛为完整 Vec3；缺省分量使用 fallback。 */
export function toVec3(value: Vec3Input | undefined | null, fallback = 0): Vec3 {
  if (value === undefined || value === null) return vec3(fallback, fallback, fallback);
  if (typeof value === "number") {
    if (!Number.isFinite(value)) return vec3(fallback, fallback, fallback);
    return vec3(value, value, value);
  }
  if (Array.isArray(value)) {
    const tuple = value as readonly [number?, number?, number?];
    return vec3(
      Number.isFinite(tuple[0]) ? (tuple[0] as number) : fallback,
      Number.isFinite(tuple[1]) ? (tuple[1] as number) : fallback,
      Number.isFinite(tuple[2]) ? (tuple[2] as number) : fallback,
    );
  }
  const object = value as { x?: number; y?: number; z?: number };
  return vec3(
    Number.isFinite(object.x) ? (object.x as number) : fallback,
    Number.isFinite(object.y) ? (object.y as number) : fallback,
    Number.isFinite(object.z) ? (object.z as number) : fallback,
  );
}

export function vadd(a: Vec3, b: Vec3): Vec3 {
  return { x: a.x + b.x, y: a.y + b.y, z: a.z + b.z };
}

export function vsub(a: Vec3, b: Vec3): Vec3 {
  return { x: a.x - b.x, y: a.y - b.y, z: a.z - b.z };
}

export function vscale(a: Vec3, scale: number): Vec3 {
  return { x: a.x * scale, y: a.y * scale, z: a.z * scale };
}

export function vmul(a: Vec3, b: Vec3): Vec3 {
  return { x: a.x * b.x, y: a.y * b.y, z: a.z * b.z };
}

export function vdot(a: Vec3, b: Vec3): number {
  return a.x * b.x + a.y * b.y + a.z * b.z;
}

export function vcross(a: Vec3, b: Vec3): Vec3 {
  return {
    x: a.y * b.z - a.z * b.y,
    y: a.z * b.x - a.x * b.z,
    z: a.x * b.y - a.y * b.x,
  };
}

export function vlength(a: Vec3): number {
  return Math.hypot(a.x, a.y, a.z);
}

export function vnormalize(a: Vec3): Vec3 {
  const length = vlength(a);
  if (length < NORMALIZE_EPS) return vec3();
  return vscale(a, 1 / length);
}

export function vequals(a: Vec3, b: Vec3, epsilon = 1e-6): boolean {
  return (
    Math.abs(a.x - b.x) <= epsilon &&
    Math.abs(a.y - b.y) <= epsilon &&
    Math.abs(a.z - b.z) <= epsilon
  );
}

/** 扁平数组上的叉积（分量直给，避免先拆对象再算）。 */
export function cross3(
  ax: number, ay: number, az: number,
  bx: number, by: number, bz: number,
): [number, number, number] {
  return [
    ay * bz - az * by,
    az * bx - ax * bz,
    ax * by - ay * bx,
  ];
}

/** 归一化三元组；退化（长度 ≈0）时返回兜底向量（默认零向量），避免除零。 */
export function normalize3(
  x: number, y: number, z: number,
  fallback: readonly [number, number, number] = [0, 0, 0],
): [number, number, number] {
  const length = Math.hypot(x, y, z);
  if (length < NORMALIZE_EPS) return [...fallback] as [number, number, number];
  return [x / length, y / length, z / length];
}

/** 三元组点积。 */
export function dot3(a: readonly number[], b: readonly number[]): number {
  return a[0] * b[0] + a[1] * b[1] + a[2] * b[2];
}

/** 三元组叉积（输入输出为定长三元组）。 */
export function crossTuple(
  a: readonly number[], b: readonly number[],
): [number, number, number] {
  return [
    a[1] * b[2] - a[2] * b[1],
    a[2] * b[0] - a[0] * b[2],
    a[0] * b[1] - a[1] * b[0],
  ];
}

/** 扁平数组中两点构成的边向量。 */
export function sub3(
  a: ArrayLike<number>, ia: number,
  b: ArrayLike<number>, ib: number,
): [number, number, number] {
  return [
    a[ia]! - b[ib]!,
    a[ia + 1]! - b[ib + 1]!,
    a[ia + 2]! - b[ib + 2]!,
  ];
}

/** 三点构成的三角形面积（叉积模长的一半），直接从扁平位置数组取。 */
export function triArea3d(
  p: ArrayLike<number>, a: number, b: number, c: number,
): number {
  const abx = p[b * 3]! - p[a * 3]!;
  const aby = p[b * 3 + 1]! - p[a * 3 + 1]!;
  const abz = p[b * 3 + 2]! - p[a * 3 + 2]!;
  const acx = p[c * 3]! - p[a * 3]!;
  const acy = p[c * 3 + 1]! - p[a * 3 + 1]!;
  const acz = p[c * 3 + 2]! - p[a * 3 + 2]!;
  const [nx, ny, nz] = cross3(abx, aby, abz, acx, acy, acz);
  return 0.5 * Math.hypot(nx, ny, nz);
}

/** 三点构成的面法线（单位化），退化面返回零向量。 */
export function faceNormal3d(
  p: ArrayLike<number>, a: number, b: number, c: number,
): [number, number, number] {
  const abx = p[b * 3]! - p[a * 3]!;
  const aby = p[b * 3 + 1]! - p[a * 3 + 1]!;
  const abz = p[b * 3 + 2]! - p[a * 3 + 2]!;
  const acx = p[c * 3]! - p[a * 3]!;
  const acy = p[c * 3 + 1]! - p[a * 3 + 1]!;
  const acz = p[c * 3 + 2]! - p[a * 3 + 2]!;
  const [nx, ny, nz] = cross3(abx, aby, abz, acx, acy, acz);
  return normalize3(nx, ny, nz);
}


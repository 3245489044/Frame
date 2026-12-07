/**
 * 纯数值向量工具。与 THREE 无关，输出结构可被适配层直接读取。
 */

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
  if (length < 1e-12) return vec3();
  return vscale(a, 1 / length);
}

export function vequals(a: Vec3, b: Vec3, epsilon = 1e-6): boolean {
  return (
    Math.abs(a.x - b.x) <= epsilon &&
    Math.abs(a.y - b.y) <= epsilon &&
    Math.abs(a.z - b.z) <= epsilon
  );
}

/**
 * 平面 AABB：布局计划与内容侧（房间配套、环带排布、建筑地块）共用的矩形运算。
 *
 * 统一语义，避免每个消费方各写一份、再各自踩一次同样的坑：
 * - 坐标是世界轴 `(x, z)`；
 * - `LayoutProp.footprint` **已经按 yaw 旋转过**，直接使用，不能再换轴；
 * - 没有 footprint 时退回 `collider`，它是资产局部轴，必须按 yaw 换轴；
 * - `gap > 0` 表示“至少留出这么多净距才算重叠”。
 */

import type { LayoutProp } from "./plan.js";

export interface Aabb {
  readonly minX: number;
  readonly minZ: number;
  readonly maxX: number;
  readonly maxZ: number;
}

/** 由中心点与占地尺寸构造 AABB。 */
export function aabbFromCenter(x: number, z: number, sizeX: number, sizeZ: number): Aabb {
  const halfX = sizeX / 2;
  const halfZ = sizeZ / 2;
  return { minX: x - halfX, maxX: x + halfX, minZ: z - halfZ, maxZ: z + halfZ };
}

/**
 * 物件的世界轴向占地。
 *
 * footprint 优先（世界轴）；否则用碰撞盒的局部轴按 yaw 换轴。
 * 两者都没有时返回 null——调用方应跳过，而不是猜一个尺寸。
 */
export function aabbOfProp(prop: LayoutProp): Aabb | null {
  if (prop.footprint) {
    const [sizeX, sizeZ] = prop.footprint;
    return aabbFromCenter(prop.position.x, prop.position.z, sizeX, sizeZ);
  }
  if (!prop.collider) return null;
  const quarterTurn = Math.abs(Math.cos(prop.yaw)) < 0.5;
  const sizeX = quarterTurn ? prop.collider.size.z : prop.collider.size.x;
  const sizeZ = quarterTurn ? prop.collider.size.x : prop.collider.size.z;
  return aabbFromCenter(prop.position.x, prop.position.z, sizeX, sizeZ);
}

/** 两个矩形是否重叠；gap 为要求的最小净距。 */
export function aabbOverlaps(a: Aabb, b: Aabb, gap = 0): boolean {
  return a.minX < b.maxX + gap && a.maxX > b.minX - gap && a.minZ < b.maxZ + gap && a.maxZ > b.minZ - gap;
}

/** outer 是否完整包含 inner。 */
export function aabbContains(outer: Aabb, inner: Aabb): boolean {
  return (
    inner.minX >= outer.minX &&
    inner.maxX <= outer.maxX &&
    inner.minZ >= outer.minZ &&
    inner.maxZ <= outer.maxZ
  );
}

/** 点是否在矩形内；inset > 0 收缩边界，inset < 0 外扩边界。 */
export function aabbContainsPoint(box: Aabb, x: number, z: number, inset = 0): boolean {
  return x > box.minX + inset && x < box.maxX - inset && z > box.minZ + inset && z < box.maxZ - inset;
}

/** 四边外扩 margin（负值即内收）。 */
export function aabbExpanded(box: Aabb, margin: number): Aabb {
  return {
    minX: box.minX - margin,
    maxX: box.maxX + margin,
    minZ: box.minZ - margin,
    maxZ: box.maxZ + margin,
  };
}

/** 两个矩形的外接矩形。 */
export function aabbUnion(a: Aabb, b: Aabb): Aabb {
  return {
    minX: Math.min(a.minX, b.minX),
    minZ: Math.min(a.minZ, b.minZ),
    maxX: Math.max(a.maxX, b.maxX),
    maxZ: Math.max(a.maxZ, b.maxZ),
  };
}

/** 局部轴向半尺寸。 */
export interface TiltHalfExtent {
  readonly hx: number;
  readonly hy: number;
  readonly hz: number;
}

/**
 * 倾斜件的保守 AABB 尺寸（世界轴全尺寸 [x, y, z]）。
 *
 * 物理层碰撞盒按轴向盒注册，不随倾斜旋转；这里把倾斜后"倒出来"的体量折算进
 * 占地与高度，避免碰撞盒比模型小一圈、玩家能擦着模型穿过去。
 * 仅低角度倾斜（rx/rz 各 ≤20°）使用；角度更大时应按完整 3×3 旋转重算投影。
 */
export function tiltedColliderSize(
  half: TiltHalfExtent,
  pitch: number,
  roll: number,
): [number, number, number] {
  const rx = Math.abs(pitch);
  const rz = Math.abs(roll);
  const hx = half.hx + Math.sin(rz) * half.hy;
  const hy = half.hy + Math.sin(rx) * half.hz + Math.sin(rz) * half.hx;
  const hz = half.hz + Math.sin(rx) * half.hy;
  return [hx * 2, hy * 2, hz * 2];
}

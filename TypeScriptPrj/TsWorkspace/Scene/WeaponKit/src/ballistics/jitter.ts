/**
 * 方向抖动：在瞄准方向上按扩散半角做圆盘均匀采样。
 *
 * 圆盘均匀（面积等概率），不是高斯随机；径向与切向偏角都在扩散锥内。
 * 采样只改方向，不改起点；随机源由项目侧注入，便于回放/测试。
 */

import type { Vec3 } from 'scene-framework';

/** 随机源接口：与 Math.random 兼容。 */
export interface RandomSource {
  next(): number;
}

/** 内置随机源（Math.random 包装）。 */
export const mathRandom: RandomSource = { next: () => Math.random() };

export interface JitterOptions {
  /** 抖动偏角（弧度，半角）。 */
  readonly coneHalfAngle: number;
  /** 随机源，默认 Math.random。 */
  readonly random?: RandomSource;
}

const UP: Vec3 = { x: 0, y: 1, z: 0 };
const FORWARD: Vec3 = { x: 0, y: 0, z: -1 };

/** 构造与方向正交的两个基向量。 */
function basis(dir: Vec3): { u: Vec3; v: Vec3 } {
  const ref = Math.abs(dir.y) < 0.999 ? UP : FORWARD;
  const u = normalize(cross(ref, dir));
  const v = cross(dir, u);
  return { u, v };
}

function cross(a: Vec3, b: Vec3): Vec3 {
  return {
    x: a.y * b.z - a.z * b.y,
    y: a.z * b.x - a.x * b.z,
    z: a.x * b.y - a.y * b.x,
  };
}

function normalize(a: Vec3): Vec3 {
  const len = Math.hypot(a.x, a.y, a.z);
  if (len < 1e-12) return { x: 0, y: 0, z: 0 };
  return { x: a.x / len, y: a.y / len, z: a.z / len };
}

/**
 * 在扩散锥内采样一个抖动方向。
 * @param direction 归一化瞄准方向。
 * @param coneHalfAngle 扩散半角（弧度）。
 * @param random 随机源。
 */
export function jitterDirection(
  direction: Vec3,
  coneHalfAngle: number,
  random: RandomSource = mathRandom,
): Vec3 {
  if (coneHalfAngle <= 0) return { ...direction };
  const { u, v } = basis(direction);

  // 圆盘均匀采样：r = sqrt(u)，保证面积等概率。
  const radius = Math.sqrt(random.next());
  const theta = random.next() * Math.PI * 2;
  const lateral = Math.cos(theta) * radius;
  const vertical = Math.sin(theta) * radius;

  const tan = Math.tan(coneHalfAngle);
  const x = u.x * lateral * tan + v.x * vertical * tan;
  const y = u.y * lateral * tan + v.y * vertical * tan;
  const z = u.z * lateral * tan + v.z * vertical * tan;

  return normalize({
    x: direction.x + x,
    y: direction.y + y,
    z: direction.z + z,
  });
}

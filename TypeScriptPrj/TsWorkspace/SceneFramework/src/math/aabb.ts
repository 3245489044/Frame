/**
 * 轴对齐包围盒（AABB）。碰撞与查询使用纯数值，不依赖 THREE.Box3。
 */

import { type Mat4, mat4TransformPoint } from "./mat4.js";
import { type Vec3, vec3 } from "./vec3.js";

export interface Aabb {
  min: Vec3;
  max: Vec3;
}

/**
 * 把局部盒（中心 offset、尺寸 size）经矩阵变换后求世界 AABB。
 * 使用 8 个角点，支持任意旋转与缩放，不假设只有平移。
 */
export function aabbFromBox(matrix: Mat4, size: Vec3, offset: Vec3 = vec3()): Aabb {
  const halfX = size.x / 2;
  const halfY = size.y / 2;
  const halfZ = size.z / 2;
  const min = vec3(Number.POSITIVE_INFINITY, Number.POSITIVE_INFINITY, Number.POSITIVE_INFINITY);
  const max = vec3(Number.NEGATIVE_INFINITY, Number.NEGATIVE_INFINITY, Number.NEGATIVE_INFINITY);

  for (let corner = 0; corner < 8; corner++) {
    const point = mat4TransformPoint(matrix, {
      x: offset.x + (corner & 1 ? halfX : -halfX),
      y: offset.y + (corner & 2 ? halfY : -halfY),
      z: offset.z + (corner & 4 ? halfZ : -halfZ),
    });
    if (point.x < min.x) min.x = point.x;
    if (point.y < min.y) min.y = point.y;
    if (point.z < min.z) min.z = point.z;
    if (point.x > max.x) max.x = point.x;
    if (point.y > max.y) max.y = point.y;
    if (point.z > max.z) max.z = point.z;
  }

  return { min, max };
}

export function aabbEquals(a: Aabb, b: Aabb, epsilon = 1e-6): boolean {
  return (
    Math.abs(a.min.x - b.min.x) <= epsilon &&
    Math.abs(a.min.y - b.min.y) <= epsilon &&
    Math.abs(a.min.z - b.min.z) <= epsilon &&
    Math.abs(a.max.x - b.max.x) <= epsilon &&
    Math.abs(a.max.y - b.max.y) <= epsilon &&
    Math.abs(a.max.z - b.max.z) <= epsilon
  );
}

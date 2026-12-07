/**
 * 4x4 矩阵工具。使用列主序、长度 16 的普通数组，元素顺序与 THREE.Matrix4 一致，
 * 适配层可直接写入 InstancedMesh / Object3D。
 */

import { type Quat, quatIdentity } from "./quat.js";
import { type Vec3, toVec3 } from "./vec3.js";

export type Mat4 = readonly number[];

export interface Transform {
  position: Vec3;
  rotation: Quat;
  scale: Vec3;
}

export function mat4Identity(): Mat4 {
  return [1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1];
}

/** 位置 + 旋转 + 缩放的组合矩阵（列主序）。 */
export function mat4Compose(position: Vec3, rotation: Quat, scale: Vec3): Mat4 {
  const { x, y, z, w } = rotation;
  const x2 = x + x;
  const y2 = y + y;
  const z2 = z + z;
  const xx = x * x2;
  const xy = x * y2;
  const xz = x * z2;
  const yy = y * y2;
  const yz = y * z2;
  const zz = z * z2;
  const wx = w * x2;
  const wy = w * y2;
  const wz = w * z2;
  const sx = scale.x;
  const sy = scale.y;
  const sz = scale.z;

  return [
    (1 - (yy + zz)) * sx,
    (xy + wz) * sx,
    (xz - wy) * sx,
    0,
    (xy - wz) * sy,
    (1 - (xx + zz)) * sy,
    (yz + wx) * sy,
    0,
    (xz + wy) * sz,
    (yz - wx) * sz,
    (1 - (xx + yy)) * sz,
    0,
    position.x,
    position.y,
    position.z,
    1,
  ];
}

export function mat4FromTransform(transform: Transform): Mat4 {
  return mat4Compose(transform.position, transform.rotation, transform.scale);
}

/** a * b：先应用 b，再应用 a。 */
export function mat4Multiply(a: Mat4, b: Mat4): Mat4 {
  const out = new Array<number>(16);
  for (let column = 0; column < 4; column++) {
    for (let row = 0; row < 4; row++) {
      out[column * 4 + row] =
        a[row] * b[column * 4] +
        a[4 + row] * b[column * 4 + 1] +
        a[8 + row] * b[column * 4 + 2] +
        a[12 + row] * b[column * 4 + 3];
    }
  }
  return out;
}

export function mat4TransformPoint(matrix: Mat4, point: Vec3): Vec3 {
  const x = point.x;
  const y = point.y;
  const z = point.z;
  return {
    x: matrix[0] * x + matrix[4] * y + matrix[8] * z + matrix[12],
    y: matrix[1] * x + matrix[5] * y + matrix[9] * z + matrix[13],
    z: matrix[2] * x + matrix[6] * y + matrix[10] * z + matrix[14],
  };
}

export function mat4TransformDirection(matrix: Mat4, direction: Vec3): Vec3 {
  const x = direction.x;
  const y = direction.y;
  const z = direction.z;
  return {
    x: matrix[0] * x + matrix[4] * y + matrix[8] * z,
    y: matrix[1] * x + matrix[5] * y + matrix[9] * z,
    z: matrix[2] * x + matrix[6] * y + matrix[10] * z,
  };
}

export function mat4Equals(a: Mat4, b: Mat4, epsilon = 1e-6): boolean {
  if (a.length !== b.length) return false;
  for (let i = 0; i < a.length; i++) {
    if (Math.abs(a[i] - b[i]) > epsilon) return false;
  }
  return true;
}

/** 便捷构造：只给位置时等价于平移矩阵。 */
export function mat4Translation(position: Vec3): Mat4 {
  return mat4Compose(position, quatIdentity(), toVec3(1));
}

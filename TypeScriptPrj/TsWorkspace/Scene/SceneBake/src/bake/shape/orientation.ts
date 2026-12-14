/**
 * 网格朝向归一（outward）。
 *
 * 收编自 `geometry.ts` 的 `faceNormalOf` / `ensureOutward`。
 *
 * 规则：**有法线时以法线为准**，逐三角把绕序对齐到法线上（只改绕序，不动法线，不改拓扑）；
 * 没有法线时才退回有向体积法。逐三角而不是逐网格：sweep 的管壁与端盖本来就是两套绕序，
 * 整网格翻只会把错误从管壁挪到端盖。
 */

import * as THREE from "three";

/** 三角形的几何法线（未归一化→归一化）；退化面返回 null。 */
function faceNormalOf(
  position: THREE.BufferAttribute,
  a: number,
  b: number,
  c: number,
): [number, number, number] | null {
  const ax = position.getX(a);
  const ay = position.getY(a);
  const az = position.getZ(a);
  const ux = position.getX(b) - ax;
  const uy = position.getY(b) - ay;
  const uz = position.getZ(b) - az;
  const vx = position.getX(c) - ax;
  const vy = position.getY(c) - ay;
  const vz = position.getZ(c) - az;
  const nx = uy * vz - uz * vy;
  const ny = uz * vx - ux * vz;
  const nz = ux * vy - uy * vx;
  const length = Math.hypot(nx, ny, nz);
  if (!(length > 1e-12)) return null;
  return [nx / length, ny / length, nz / length];
}

/**
 * 朝向归一：保证「绕序（glTF 的正面定义）与顶点法线同向」这一条 glTF 硬约束。
 *
 * 早先的实现只看有向体积：体积为负就把**索引和法线一起**翻。这个规则对「法线由绕序
 * 推出来的网格」（`computeVertexNormals`）是对的，但对**解析法线**的网格（ellipsoid 的
 * 椭球法线、sweep 的管壁法线）是错的——它们的法线本来就朝外，只是绕序反了；一起翻的
 * 结果是绕序正了、法线朝里，两者永远互相顶着。
 */
export function ensureOutward(geometry: THREE.BufferGeometry): void {
  const position = geometry.getAttribute("position") as THREE.BufferAttribute;
  const index = geometry.getIndex();
  if (!index) return;

  const normal = geometry.getAttribute("normal") as THREE.BufferAttribute | undefined;
  if (normal && normal.count === position.count) {
    let flippedCount = 0;
    for (let i = 0; i < index.count; i += 3) {
      const a = index.getX(i);
      const b = index.getX(i + 1);
      const c = index.getX(i + 2);
      const face = faceNormalOf(position, a, b, c);
      if (!face) continue;
      // 三个顶点的法线求和当方向（个别顶点法线异常时不至于一票否决）。
      const nx = normal.getX(a) + normal.getX(b) + normal.getX(c);
      const ny = normal.getY(a) + normal.getY(b) + normal.getY(c);
      const nz = normal.getZ(a) + normal.getZ(b) + normal.getZ(c);
      if (nx * face[0] + ny * face[1] + nz * face[2] >= 0) continue;
      index.setX(i + 1, c);
      index.setX(i + 2, b);
      flippedCount += 1;
    }
    if (flippedCount > 0) index.needsUpdate = true;
    return;
  }

  let volume = 0;
  for (let i = 0; i < index.count; i += 3) {
    const a = index.getX(i) * 3;
    const b = index.getX(i + 1) * 3;
    const c = index.getX(i + 2) * 3;
    const ax = position.getX(a / 3);
    const ay = position.getY(a / 3);
    const az = position.getZ(a / 3);
    const bx = position.getX(b / 3);
    const by = position.getY(b / 3);
    const bz = position.getZ(b / 3);
    const cx = position.getX(c / 3);
    const cy = position.getY(c / 3);
    const cz = position.getZ(c / 3);
    volume += ax * (by * cz - bz * cy) - ay * (bx * cz - bz * cx) + az * (bx * cy - by * cx);
  }
  if (volume >= 0) return;
  const flipped: number[] = [];
  for (let i = 0; i < index.count; i += 3) {
    flipped.push(index.getX(i), index.getX(i + 2), index.getX(i + 1));
  }
  geometry.setIndex(flipped);
}

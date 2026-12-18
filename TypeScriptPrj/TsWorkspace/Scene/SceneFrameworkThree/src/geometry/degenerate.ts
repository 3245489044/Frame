/**
 * 退化三角清理内核（geometry）。
 *
 * 合并后的三角汤里，倒角 / 圆角端点会残留极薄三角；拓扑硬约束要求 degenerate=0，
 * 这里在几何出口统一清理并保留全部顶点属性（position / normal / color / uv …）。
 *
 * 纯几何求值，不识别主体 id / 场景坐标。
 */

import * as THREE from "three";

/**
 * 剔除零面积退化三角。
 *
 * 输入可为已索引或未索引几何；返回保留下来的几何。若全部三角都非退化，原样返回。
 * 输出几何重建全部顶点缓冲，原几何不被就地修改。
 */
export function stripDegenerateTriangles(geometry: THREE.BufferGeometry): THREE.BufferGeometry {
  const position = geometry.getAttribute("position") as THREE.BufferAttribute | undefined;
  if (!position || position.count < 3) return geometry;
  const index = geometry.getIndex();
  const triangleCount = index ? Math.floor(index.count / 3) : Math.floor(position.count / 3);
  const kept: number[] = [];
  const a = new THREE.Vector3();
  const b = new THREE.Vector3();
  const c = new THREE.Vector3();
  const ab = new THREE.Vector3();
  const ac = new THREE.Vector3();
  const cross = new THREE.Vector3();
  const vertexAt = (offset: number): number => (index ? index.getX(offset) : offset);
  for (let t = 0; t < triangleCount; t++) {
    a.fromBufferAttribute(position, vertexAt(t * 3));
    b.fromBufferAttribute(position, vertexAt(t * 3 + 1));
    c.fromBufferAttribute(position, vertexAt(t * 3 + 2));
    ab.subVectors(b, a);
    ac.subVectors(c, a);
    cross.crossVectors(ab, ac);
    // 与拓扑审计 degenerateArea=1e-10 同口径（面积=|cross|/2 < 1e-10，即 |cross| < 2e-10）；
    // 阈值放大到 1e-7 会误删倒角层的细长有效三角，在闭合面上撕出边界。
    if (cross.lengthSq() >= 4e-20) kept.push(t);
  }
  if (kept.length === triangleCount) return geometry;

  const next = new THREE.BufferGeometry();
  for (const [name, attribute] of Object.entries(geometry.attributes)) {
    const attr = attribute as THREE.BufferAttribute;
    const itemSize = attr.itemSize;
    const source = attr.array as ArrayLike<number>;
    const out = new Float32Array(kept.length * 3 * itemSize);
    let cursor = 0;
    for (const t of kept) {
      for (let corner = 0; corner < 3; corner++) {
        const vertex = vertexAt(t * 3 + corner);
        for (let k = 0; k < itemSize; k++) out[cursor++] = source[vertex * itemSize + k] as number;
      }
    }
    next.setAttribute(name, new THREE.BufferAttribute(out, itemSize, attr.normalized));
  }
  next.computeBoundingBox();
  next.computeBoundingSphere();
  geometry.dispose();
  return next;
}



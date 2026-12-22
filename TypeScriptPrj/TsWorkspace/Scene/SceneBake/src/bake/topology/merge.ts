import * as THREE from "three";

/**
 * 把多个 `BufferGeometry` 合并成一个（只保留 position / normal / uv / index）。
 *
 * 生成器层需要它：一个「一件」模型在语义上是一体的（一只靴子 = 靴面 + 鞋底 + 后跟块），
 * 但在几何上是三段各自成形的曲面。分开烘会在装配层变成三个网格批次，
 * 所以生成器内部合并，对外仍是一件。
 */
export function mergeGeometries(geometries: readonly THREE.BufferGeometry[]): THREE.BufferGeometry {
  if (geometries.length === 0) throw new Error("mergeGeometries 至少需要 1 个几何");
  if (geometries.length === 1) return geometries[0]!;

  const positions: number[] = [];
  const normals: number[] = [];
  const uvs: number[] = [];
  const indices: number[] = [];
  let vertexOffset = 0;
  let surfaceMesh: { faces?: number[][]; sharp?: [number, number][]; crease?: [number, number][]; seam?: [number, number][] } | undefined;

  for (const geometry of geometries) {
    const position = geometry.getAttribute("position") as THREE.BufferAttribute | undefined;
    if (!position) throw new Error("mergeGeometries 的输入缺少 position 属性");
    const normal = geometry.getAttribute("normal") as THREE.BufferAttribute | undefined;
    const uv = geometry.getAttribute("uv") as THREE.BufferAttribute | undefined;
    for (let i = 0; i < position.count; i++) {
      positions.push(position.getX(i), position.getY(i), position.getZ(i));
      normals.push(normal ? normal.getX(i) : 0, normal ? normal.getY(i) : 0, normal ? normal.getZ(i) : 1);
      uvs.push(uv ? uv.getX(i) : 0, uv ? uv.getY(i) : 0);
    }
    const index = geometry.getIndex();
    if (index) {
      for (let i = 0; i < index.count; i++) indices.push(index.getX(i) + vertexOffset);
    } else {
      for (let i = 0; i < position.count; i++) indices.push(i + vertexOffset);
    }
    const decl = (geometry.userData as { surfaceMesh?: { faces?: readonly (readonly number[])[]; sharp?: readonly (readonly [number, number])[]; crease?: readonly (readonly [number, number])[]; seam?: readonly (readonly [number, number])[] } } | undefined)?.surfaceMesh;
    if (decl?.faces?.length) {
      surfaceMesh ??= { faces: [], sharp: [], crease: [], seam: [] };
      for (const face of decl.faces) surfaceMesh.faces!.push(face.map((vertex) => vertex + vertexOffset));
      for (const [a, b] of decl.crease ?? []) surfaceMesh.crease!.push([a + vertexOffset, b + vertexOffset]);
      for (const [a, b] of decl.sharp ?? []) surfaceMesh.sharp!.push([a + vertexOffset, b + vertexOffset]);
      for (const [a, b] of decl.seam ?? []) surfaceMesh.seam!.push([a + vertexOffset, b + vertexOffset]);
    }
    vertexOffset += position.count;
  }

  const merged = new THREE.BufferGeometry();
  merged.setAttribute("position", new THREE.Float32BufferAttribute(positions, 3));
  merged.setAttribute("normal", new THREE.Float32BufferAttribute(normals, 3));
  merged.setAttribute("uv", new THREE.Float32BufferAttribute(uvs, 2));
  merged.setIndex(indices);
  if (surfaceMesh) merged.userData = { surfaceMesh };
  merged.computeBoundingBox();
  merged.computeBoundingSphere();
  return merged;
}

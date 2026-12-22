/**
 * 椭球原语：UV 参数化 + 解析法线 `(x/rx², y/ry², z/rz²)`。
 *
 * 收编自 `geometry.ts`。两极收成**单个顶点**：此前按 `rings+1` 圈铺，两极那一圈的
 * 全 `segments+1` 个顶点互相重合，扇面上的三角形面积恒为 0——每个椭球在退化判据里
 * 都会按「经度段数」扣分（实测：头 168、骨盆 144、关节 96）。
 */

import * as THREE from "three";
import { ensureOutward } from "./orientation.js";
import { declareSurfaceFaces } from "../topology/surfaceMesh.js";

export interface EllipsoidOptions {
  /** 三轴半径 `[rx, ry, rz]`。 */
  readonly radii: readonly [number, number, number];
  /** 经度分段。 */
  readonly segments: number;
  /** 纬度分段。 */
  readonly rings: number;
}

export function ellipsoidGeometry(options: EllipsoidOptions): THREE.BufferGeometry {
  const [rx, ry, rz] = options.radii.map((value) => Math.max(1e-4, value)) as [number, number, number];
  const segments = Math.max(6, Math.min(Math.round(options.segments), 128));
  const rings = Math.max(3, Math.min(Math.round(options.rings), 128));
  const positions: number[] = [];
  const normals: number[] = [];
  const uvs: number[] = [];

  // 北极
  positions.push(0, ry, 0);
  normals.push(0, 1, 0);
  uvs.push(0.5, 0);
  const rowStart: number[] = [];
  for (let iy = 1; iy < rings; iy++) {
    rowStart.push(positions.length / 3);
    const phi = (iy / rings) * Math.PI;
    const sinPhi = Math.sin(phi);
    const cosPhi = Math.cos(phi);
    for (let ix = 0; ix < segments; ix++) {
      const theta = (ix / segments) * Math.PI * 2;
      const x = sinPhi * Math.cos(theta) * rx;
      const y = cosPhi * ry;
      const z = sinPhi * Math.sin(theta) * rz;
      positions.push(x, y, z);
      const nx = x / (rx * rx);
      const ny = y / (ry * ry);
      const nz = z / (rz * rz);
      const length = Math.hypot(nx, ny, nz) || 1;
      normals.push(nx / length, ny / length, nz / length);
      uvs.push(ix / segments, iy / rings);
    }
  }
  // 南极
  const south = positions.length / 3;
  positions.push(0, -ry, 0);
  normals.push(0, -1, 0);
  uvs.push(0.5, 1);

  const indices: number[] = [];
  const faces: number[][] = [];
  const firstRow = rowStart[0]!;
  for (let ix = 0; ix < segments; ix++) {
    const a = firstRow + ix;
    const b = firstRow + ((ix + 1) % segments);
    indices.push(0, a, b);
    faces.push([0, a, b]);
  }
  for (let row = 0; row < rowStart.length - 1; row++) {
    const upper = rowStart[row]!;
    const lower = rowStart[row + 1]!;
    for (let ix = 0; ix < segments; ix++) {
      const next = (ix + 1) % segments;
      indices.push(upper + ix, lower + ix, upper + next);
      indices.push(upper + next, lower + ix, lower + next);
      faces.push([upper + ix, lower + ix, lower + next, upper + next]);
    }
  }
  const lastRow = rowStart[rowStart.length - 1]!;
  for (let ix = 0; ix < segments; ix++) {
    const a = lastRow + ix;
    const b = lastRow + ((ix + 1) % segments);
    indices.push(south, b, a);
    faces.push([south, b, a]);
  }

  const geometry = new THREE.BufferGeometry();
  geometry.setAttribute("position", new THREE.Float32BufferAttribute(positions, 3));
  geometry.setAttribute("normal", new THREE.Float32BufferAttribute(normals, 3));
  geometry.setAttribute("uv", new THREE.Float32BufferAttribute(uvs, 2));
  geometry.setIndex(indices);
  ensureOutward(geometry);
  declareSurfaceFaces(geometry, faces);
  geometry.computeBoundingBox();
  geometry.computeBoundingSphere();
  return geometry;
}

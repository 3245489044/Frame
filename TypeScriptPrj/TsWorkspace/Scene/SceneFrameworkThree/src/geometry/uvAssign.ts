/**
 * UV 兜底投影内核（geometry）。
 *
 * 按几何类型分流：回转 / 扫掠体用解析柱面 UV，不规则团块用球面投影，盒类直边件用
 * 法线主轴盒式投影；已有 UV 的几何保持原样（不重复覆盖）。
 *
 * 纯几何求值，不识别主体 id / 场景坐标。
 */

import * as THREE from "three";

/** UV 几何类型：决定投影方式。 */
export type UvKind = "cylindrical" | "spherical" | "box";

/** 柱面 / 环面解析 UV：u 沿轴向（0..1），v 沿周向（0..1，回绕不跳变）。 */
export function assignCylindricalUv(geometry: THREE.BufferGeometry): void {
  const position = geometry.getAttribute("position") as THREE.BufferAttribute | undefined;
  if (!position) return;
  const count = position.count;
  const uvs = new Float32Array(count * 2);

  let minX = Infinity;
  let maxX = -Infinity;
  for (let i = 0; i < count; i += 1) {
    const x = position.getX(i);
    if (x < minX) minX = x;
    if (x > maxX) maxX = x;
  }
  const span = Math.max(1e-6, maxX - minX);

  for (let i = 0; i < count; i += 1) {
    const x = position.getX(i);
    const y = position.getY(i);
    const z = position.getZ(i);
    uvs[i * 2] = (x - minX) / span;
    uvs[i * 2 + 1] = Math.atan2(z, y) / (Math.PI * 2) + 0.5;
  }
  geometry.setAttribute("uv", new THREE.BufferAttribute(uvs, 2));
}

/** 球面等距投影 UV：不规则团块兜底。 */
export function assignSphericalUv(geometry: THREE.BufferGeometry): void {
  const position = geometry.getAttribute("position") as THREE.BufferAttribute | undefined;
  if (!position) return;
  const count = position.count;
  const uvs = new Float32Array(count * 2);
  for (let i = 0; i < count; i += 1) {
    const x = position.getX(i);
    const y = position.getY(i);
    const z = position.getZ(i);
    const len = Math.max(Math.hypot(x, y, z), 1e-6);
    uvs[i * 2] = Math.atan2(z, x) / (Math.PI * 2) + 0.5;
    uvs[i * 2 + 1] = Math.asin(Math.max(-1, Math.min(1, y / len))) / Math.PI + 0.5;
  }
  geometry.setAttribute("uv", new THREE.BufferAttribute(uvs, 2));
}

/** 法线主轴盒式投影 UV：盒类直边件兜底；`tileMeters` 控制米制平铺密度。 */
export function assignBoxUv(geometry: THREE.BufferGeometry, tileMeters = 0.2): void {
  const position = geometry.getAttribute("position") as THREE.BufferAttribute | undefined;
  if (!position) return;
  const count = position.count;
  let normal = geometry.getAttribute("normal") as THREE.BufferAttribute | undefined;
  if (!normal) {
    geometry.computeVertexNormals();
    normal = geometry.getAttribute("normal") as THREE.BufferAttribute | undefined;
  }
  const inv = 1 / Math.max(0.01, tileMeters);
  const uvs = new Float32Array(count * 2);
  for (let i = 0; i < count; i += 1) {
    const x = position.getX(i);
    const y = position.getY(i);
    const z = position.getZ(i);
    const nx = Math.abs(normal ? normal.getX(i) : 0);
    const ny = Math.abs(normal ? normal.getY(i) : 0);
    const nz = Math.abs(normal ? normal.getZ(i) : 0);
    let u: number;
    let v: number;
    if (nx >= ny && nx >= nz) {
      u = z;
      v = y;
    } else if (ny >= nx && ny >= nz) {
      u = x;
      v = z;
    } else {
      u = x;
      v = y;
    }
    uvs[i * 2] = u * inv;
    uvs[i * 2 + 1] = v * inv;
  }
  geometry.setAttribute("uv", new THREE.BufferAttribute(uvs, 2));
}

/**
 * 按几何类型补 UV；已有 UV 直接保留。
 * @param kind 几何类型；`cylindrical` 柱/环/管，`spherical` 团块，`box` 盒类直边件。
 * @param tileMeters 盒式投影平铺密度（仅 box 生效）。
 */
export function assignUv(geometry: THREE.BufferGeometry, kind: UvKind, tileMeters = 0.2): void {
  if (geometry.getAttribute("uv")) return;
  switch (kind) {
    case "cylindrical":
      assignCylindricalUv(geometry);
      break;
    case "spherical":
      assignSphericalUv(geometry);
      break;
    case "box":
      assignBoxUv(geometry, tileMeters);
      break;
  }
}

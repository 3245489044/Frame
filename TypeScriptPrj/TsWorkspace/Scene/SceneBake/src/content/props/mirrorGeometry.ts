/**
 * 几何翻面（mirror）：把成型后的网格做 x 反射。
 *
 * 为什么放在几何层而不是参数层：参数里的 x 是遍布各处的（脊线、lateral、origin、bow…），
 * 逐个取负既不可完备也不可能通用。反射是**对成型网格的整体变换**，所以对每一个 kind
 * 都成立，新加的 kind 自动获得对称能力，不用再写一遍镜像逻辑。
 *
 * 反射必须同时处理三件事，少一件就会出现黑面或翻面法线：
 * 1. 位置 x 取负；
 * 2. 法线 x 取负（反射的法线变换就是反射本身，不能靠重算——解析法线的件会丢精度）；
 * 3. 三角形绕序反转（反射把右手系变左手系，绕序不反转就成了内翻）。
 */

import * as THREE from "three";
import { MIRROR_PARAM } from "../../recipe/mirror.js";

function isMirrored(params: Readonly<Record<string, unknown>>): boolean {
  return params[MIRROR_PARAM] === "x";
}

/** 返回反射后的新几何；未声明镜像时原样返回（不复制）。 */
export function mirrorGeometryX(geometry: THREE.BufferGeometry): THREE.BufferGeometry {
  const mirrored = geometry.clone();

  const position = mirrored.getAttribute("position") as THREE.BufferAttribute | undefined;
  if (!position) return geometry;
  const posArray = position.array as Float32Array | number[];
  for (let index = 0; index < posArray.length; index += 3) {
    posArray[index] = -(posArray[index] as number);
  }
  position.needsUpdate = true;

  const normal = mirrored.getAttribute("normal") as THREE.BufferAttribute | undefined;
  if (normal) {
    const normalArray = normal.array as Float32Array | number[];
    for (let index = 0; index < normalArray.length; index += 3) {
      normalArray[index] = -(normalArray[index] as number);
    }
    normal.needsUpdate = true;
  }

  const indexAttr = mirrored.getIndex();
  if (indexAttr) {
    const indexArray = indexAttr.array as Uint16Array | Uint32Array;
    for (let index = 0; index < indexArray.length; index += 3) {
      const b = indexArray[index + 1] as number;
      indexArray[index + 1] = indexArray[index + 2] as number;
      indexArray[index + 2] = b;
    }
    indexAttr.needsUpdate = true;
  }

  mirrored.computeBoundingBox();
  mirrored.computeBoundingSphere();
  return mirrored;
}

/** 按参数里的镜像声明处理几何（未声明时原样返回）。 */
export function applyMirrorParam(
  params: Readonly<Record<string, unknown>>,
  geometry: THREE.BufferGeometry,
): THREE.BufferGeometry {
  return isMirrored(params) ? mirrorGeometryX(geometry) : geometry;
}

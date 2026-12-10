/**
 * 几何翻面（mirror）：把成型后的网格沿声明轴反射。
 *
 * 为什么放在几何层而不是参数层：参数里的坐标是遍布各处的（脊线、lateral、origin、bow、arc…），
 * 逐个取负既不可完备也不可能通用。反射是**对成型网格的整体变换**，所以对每一个 kind
 * 都成立，新加的 kind 自动获得对称能力，不用再写一遍镜像逻辑。
 *
 * 反射必须同时处理四件事，少一件就会出现黑面、翻面法线或「凹凸朝反方向受光」：
 * 1. 位置在该轴取负（只做**过本地原点**的纯反射；镜像面的偏移由落点承担，见 recipe/mirror.ts）；
 * 2. 法线该轴取负（反射的法线变换就是反射本身，不能靠重算——解析法线的件会丢精度）；
 * 3. 三角形绕序反转（反射把右手系变左手系，绕序不反转就成了内翻）；
 * 4. UV 的一手性取反（沿 x 翻 → u 取负，沿 y/z 翻 → v 取负），否则切线空间法线的 nx/ny
 *    与世界凹凸方向相反，平涂贴图看不出来，法线贴图一眼假。
 */

import * as THREE from "three";
import { MIRROR_PARAM, readMirrorSpec, type MirrorSpec } from "../../recipe/mirror.js";

/** 返回反射后的新几何；未声明镜像时原样返回（不复制）。 */
export function mirrorGeometry(
  geometry: THREE.BufferGeometry,
  spec: MirrorSpec = { axis: "x", at: 0 },
): THREE.BufferGeometry {
  const mirrored = geometry.clone();
  const axis = spec.axis === "x" ? 0 : spec.axis === "y" ? 1 : 2;

  const position = mirrored.getAttribute("position") as THREE.BufferAttribute | undefined;
  if (!position) return geometry;
  const posArray = position.array as Float32Array | number[];
  for (let index = axis; index < posArray.length; index += 3) {
    posArray[index] = -(posArray[index] as number);
  }
  position.needsUpdate = true;

  const normal = mirrored.getAttribute("normal") as THREE.BufferAttribute | undefined;
  if (normal) {
    const normalArray = normal.array as Float32Array | number[];
    for (let index = axis; index < normalArray.length; index += 3) {
      normalArray[index] = -(normalArray[index] as number);
    }
    normal.needsUpdate = true;
  }

  const uv = mirrored.getAttribute("uv") as THREE.BufferAttribute | undefined;
  if (uv && uv.itemSize >= 2) {
    const uvArray = uv.array as Float32Array | number[];
    const channel = spec.axis === "x" ? 0 : 1;
    for (let index = channel; index < uvArray.length; index += uv.itemSize) {
      uvArray[index] = -(uvArray[index] as number);
    }
    uv.needsUpdate = true;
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
  const spec = readMirrorSpec(params[MIRROR_PARAM], "params.mirror");
  return spec ? mirrorGeometry(geometry, spec) : geometry;
}

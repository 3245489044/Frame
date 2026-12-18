/**
 * 边相邻折痕法线合并（3A 曲面口径）。
 *
 * 与同目录 `creaseNormals`（位置哈希归组，面向未索引几何）互补：本模块在已索引
 * BufferGeometry 上按共享边做相邻面合并，规避未焊接顶点上的位置哈希拆组，以及
 * 端盖扇心被并入侧面平滑组导致的管口黑圈、圆角带高光断带。
 *
 * 1. 以边为单位建邻接表，替代纯位置哈希；
 * 2. 相邻面法线夹角低于折痕阈值才合并加权法线，硬边自然断开；
 * 3. 端盖三角扇（显式声明的盖面顶点集）法线独立，不与侧面合组。
 *
 * 纯几何求值，不依赖涂装 / 材质通道；输出写入 `normal` 属性。
 */

import * as THREE from "three";

/** 折痕合并选项。 */
export interface CreaseNormalOptions {
  /** 折痕角（度）；相邻面法线夹角小于该值才合并。缺省 50。 */
  readonly creaseDeg?: number;
  /** 端盖顶点索引集合（扇心 + 盖环点）；这些顶点法线不与侧面合并。 */
  readonly capVertices?: ReadonlySet<number>;
}

/** 边键（归一序）。 */
function edgeKey(a: number, b: number): string {
  return a < b ? `${a}_${b}` : `${b}_${a}`;
}

/**
 * 按边相邻关系重算法线：侧面相邻面按折痕角合并加权面法线；端盖顶点保留平面法线。
 *
 * 输入应为已索引 BufferGeometry；未索引几何先由调用方焊接 / 出索引。
 */
export function creaseNormalsByEdge(
  geometry: THREE.BufferGeometry,
  options: CreaseNormalOptions = {},
): void {
  const position = geometry.getAttribute("position") as THREE.BufferAttribute | undefined;
  if (!position) return;
  const index = geometry.getIndex();
  if (!index) return;

  const cosLimit = Math.cos(((options.creaseDeg ?? 50) * Math.PI) / 180);
  const cap = options.capVertices;

  const triCount = Math.floor(index.count / 3);
  // 每三角的面法线与面积权重。
  const faceNx = new Float32Array(triCount);
  const faceNy = new Float32Array(triCount);
  const faceNz = new Float32Array(triCount);
  const faceMag = new Float32Array(triCount);

  const px = (v: number): number => position.getX(v);
  const py = (v: number): number => position.getY(v);
  const pz = (v: number): number => position.getZ(v);

  for (let f = 0; f < triCount; f += 1) {
    const a = index.getX(f * 3);
    const b = index.getX(f * 3 + 1);
    const c = index.getX(f * 3 + 2);
    const e1x = px(b) - px(a);
    const e1y = py(b) - py(a);
    const e1z = pz(b) - pz(a);
    const e2x = px(c) - px(a);
    const e2y = py(c) - py(a);
    const e2z = pz(c) - pz(a);
    let nx = e1y * e2z - e1z * e2y;
    let ny = e1z * e2x - e1x * e2z;
    let nz = e1x * e2y - e1y * e2x;
    const mag = Math.hypot(nx, ny, nz);
    if (mag > 1e-12) {
      nx /= mag;
      ny /= mag;
      nz /= mag;
    }
    faceNx[f] = nx;
    faceNy[f] = ny;
    faceNz[f] = nz;
    faceMag[f] = mag;
  }

  // 边 → 共享三角列表（实体水密时每条边 2 个三角）。
  const edgeFaces = new Map<string, number[]>();
  const pushEdge = (a: number, b: number, f: number): void => {
    const k = edgeKey(a, b);
    const list = edgeFaces.get(k);
    if (list) list.push(f);
    else edgeFaces.set(k, [f]);
  };

  const vertFaces: number[][] = [];
  for (let f = 0; f < triCount; f += 1) {
    const a = index.getX(f * 3);
    const b = index.getX(f * 3 + 1);
    const c = index.getX(f * 3 + 2);
    pushEdge(a, b, f);
    pushEdge(b, c, f);
    pushEdge(c, a, f);
    for (const v of [a, b, c]) {
      (vertFaces[v] ??= []).push(f);
    }
  }

  const vertexCount = position.count;
  const out = new Float32Array(vertexCount * 3);

  const isCap = (v: number): boolean => cap !== undefined && cap.has(v);

  for (let v = 0; v < vertexCount; v += 1) {
    const faces = vertFaces[v];
    if (!faces || faces.length === 0) continue;

    // 端盖顶点：取所属盖面法线的平均（平面法线），不向侧面合并。
    if (isCap(v)) {
      let sx = 0;
      let sy = 0;
      let sz = 0;
      for (const f of faces) {
        sx += faceNx[f]!;
        sy += faceNy[f]!;
        sz += faceNz[f]!;
      }
      const len = Math.hypot(sx, sy, sz) || 1;
      out[v * 3] = sx / len;
      out[v * 3 + 1] = sy / len;
      out[v * 3 + 2] = sz / len;
      continue;
    }

    // 侧面：基准法线取「面积加权全邻域平均」再按折痕角筛选（与面顺序无关，消除首面偏置）。
    let ax = 0;
    let ay = 0;
    let az = 0;
    for (const f of faces) {
      const m = faceMag[f] ?? 1;
      ax += faceNx[f]! * m;
      ay += faceNy[f]! * m;
      az += faceNz[f]! * m;
    }
    const alen = Math.hypot(ax, ay, az) || 1;
    const bx = ax / alen;
    const by = ay / alen;
    const bz = az / alen;
    let sx = 0;
    let sy = 0;
    let sz = 0;
    for (const f of faces) {
      const dot = faceNx[f]! * bx + faceNy[f]! * by + faceNz[f]! * bz;
      if (dot >= cosLimit) {
        const m = faceMag[f] ?? 1;
        sx += faceNx[f]! * m;
        sy += faceNy[f]! * m;
        sz += faceNz[f]! * m;
      }
    }
    const len = Math.hypot(sx, sy, sz) || 1;
    out[v * 3] = sx / len;
    out[v * 3 + 1] = sy / len;
    out[v * 3 + 2] = sz / len;
  }

  geometry.setAttribute("normal", new THREE.BufferAttribute(out, 3));
}

/**
 * 环放样算子（ringLoft）：框架内「截面环序列 → 三角网格」的唯一出口。
 *
 * 输入是一串沿骨架排布的截面环（`RingLoftRing`：环点 + 原点 + 右手标架 u/v + 可选
 * 扭转 / 偏移 / 缩放 + 轴向参数 t），输出带索引、UV、折痕法线与涂装属性的
 * BufferGeometry。`sectionSweep`（z 轴直线）与 `sweepSolid`（任意 3D 骨架）都只是
 * 构造环序列的薄封装：
 *
 * - **绕序**：环在 (u, v) 平面逆时针、沿 u×v 方向推进；侧面 (a_i, a_j, b_i) /
 *   (a_j, b_j, b_i) 朝外；起始端盖反序（外法线 -），末端端盖正序（外法线 +）。
 * - **端盖**：质心扇形（环相对中心星形，不自交）；盖环顶点 + 扇心进入折痕隔离集合。
 * - **法线唯一出口**：`creaseNormalsByEdge`（带端盖隔离）→ `paintGeometry(keepNormals)`。
 * - **UV**：不给 `uvTile` 时为归一化柱面坐标 (t, k/N)；给 `uvTile`（米）时按真实弧长
 *   与最大环周长做米制柱面投影（u = arc/tile，v = (k/N)·perimeter/tile）。
 */

import * as THREE from "three";
import type { P2, SurfacePaint, V3 } from "./solid.js";
import { paintGeometry } from "./solid.js";
import { creaseNormalsByEdge } from "./creaseNormals.js";

/** 一个放样截面环及其在骨架上的放置。 */
export interface RingLoftRing {
  /** 沿轴参数 t（归一化→写 UV；米制模式缺省 arc 时也用它）。 */
  readonly t: number;
  /** 沿轴弧长（米，可选）；给 `uvTile` 时写 UV.u。 */
  readonly arc?: number;
  /** 截面局部环点（x 横向、y 纵向，相对截面中心）。 */
  readonly ring: readonly P2[];
  /** 环中心在骨架上的位置。 */
  readonly origin: V3;
  /** 截面局部 +x 轴（单位向量）。 */
  readonly u: V3;
  /** 截面局部 +y 轴（单位向量）。 */
  readonly v: V3;
  /** 绕骨架切线的扭转角（弧度，默认 0）。 */
  readonly twist?: number;
  /** 截面中心相对骨架的局部偏移 [x, y]（默认 [0, 0]）。 */
  readonly offset?: readonly [number, number];
  /** 截面局部缩放 [x, y]（默认 [1, 1]）。 */
  readonly scale?: readonly [number, number];
}

export interface RingLoftSpec {
  readonly rings: readonly RingLoftRing[];
  readonly capStart?: boolean;
  readonly capEnd?: boolean;
  /** 折痕角（度，默认 45）。 */
  readonly crease?: number;
  readonly paint?: SurfacePaint;
  /** 米制 UV 周期（米/纹理周期）；省略时为归一化 (t, k/N)。 */
  readonly uvTile?: number;
}

export interface RingLoftResult {
  readonly geometry: THREE.BufferGeometry;
  readonly ringCount: number;
  readonly ringSize: number;
  readonly outerTriangles: number[];
  readonly capTriangles: number[];
}

/** 环放样：截面环序列 → 索引网格（含 UV / 折痕法线 / 涂装）。 */
export function ringLoft(spec: RingLoftSpec): RingLoftResult {
  const ringsIn = spec.rings;
  if (!Array.isArray(ringsIn) || ringsIn.length < 2) {
    throw new Error("[ringLoft] 至少需要 2 个截面环");
  }
  const count = ringsIn[0]!.ring.length;
  if (count < 3) throw new Error(`[ringLoft] 截面环点数不足: ${count}`);
  for (let s = 0; s < ringsIn.length; s += 1) {
    const item = ringsIn[s]!;
    if (item.ring.length !== count) throw new Error(`[ringLoft] 环[${s}] 点数 ${item.ring.length} 与首环 ${count} 不一致`);
    for (const point of item.ring) {
      if (!Number.isFinite(point[0]) || !Number.isFinite(point[1])) {
        throw new Error(`[ringLoft] 环[${s}] 含非有限坐标`);
      }
    }
  }
  const capStart = spec.capStart !== false;
  const capEnd = spec.capEnd !== false;
  const tile = spec.uvTile !== undefined && spec.uvTile > 0 ? spec.uvTile : undefined;

  // 第一遍：展开全部环的世界坐标与周长（米制 UV 需要最大周长）。
  const ringPositions: number[][] = [];
  const perimeters: number[] = [];
  let maxPerimeter = 0;
  for (const item of ringsIn) {
    const twist = item.twist ?? 0;
    const cos = Math.cos(twist);
    const sin = Math.sin(twist);
    const off = item.offset ?? [0, 0];
    const sc = item.scale ?? [1, 1];
    const [ox, oy, oz] = item.origin;
    const [ux, uy, uz] = item.u;
    const [vx, vy, vz] = item.v;
    const cx = ox + ux * off[0] + vx * off[1];
    const cy = oy + uy * off[0] + vy * off[1];
    const cz = oz + uz * off[0] + vz * off[1];
    const coords: number[] = [];
    let perimeter = 0;
    let prevX = 0;
    let prevY = 0;
    let prevZ = 0;
    for (let i = 0; i < count; i += 1) {
      const point = item.ring[i]!;
      const x = point[0] * sc[0];
      const y = point[1] * sc[1];
      const ru = x * cos - y * sin;
      const rv = x * sin + y * cos;
      const wx = cx + ux * ru + vx * rv;
      const wy = cy + uy * ru + vy * rv;
      const wz = cz + uz * ru + vz * rv;
      if (!Number.isFinite(wx) || !Number.isFinite(wy) || !Number.isFinite(wz)) {
        throw new Error("[ringLoft] 环点变换后出现非有限坐标");
      }
      coords.push(wx, wy, wz);
      if (i > 0) perimeter += Math.hypot(wx - prevX, wy - prevY, wz - prevZ);
      prevX = wx;
      prevY = wy;
      prevZ = wz;
    }
    if (count > 1) {
      const first = coords[0]!;
      const lastIndex = (count - 1) * 3;
      perimeter += Math.hypot(first - coords[lastIndex]!, coords[1]! - coords[lastIndex + 1]!, coords[2]! - coords[lastIndex + 2]!);
    }
    ringPositions.push(coords);
    perimeters.push(perimeter);
    if (perimeter > maxPerimeter) maxPerimeter = perimeter;
  }

  const positions: number[] = [];
  const uvs: number[] = [];
  const indices: number[] = [];
  const ringIdx: number[][] = [];
  const ringU = (item: RingLoftRing): number => {
    if (tile === undefined) return item.t;
    return (item.arc ?? item.t) / tile;
  };
  for (let s = 0; s < ringsIn.length; s += 1) {
    const item = ringsIn[s]!;
    const coords = ringPositions[s]!;
    const base = positions.length / 3;
    const slot: number[] = [];
    for (let i = 0; i < count; i += 1) {
      positions.push(coords[i * 3]!, coords[i * 3 + 1]!, coords[i * 3 + 2]!);
      slot.push(base + i);
    }
    const uCoord = ringU(item);
    const vScale = tile === undefined ? 1 : maxPerimeter / tile;
    for (let i = 0; i < count; i += 1) {
      const frac = i / count;
      uvs.push(uCoord, tile === undefined ? frac : frac * vScale);
    }
    ringIdx.push(slot);
  }

  const outerTriangles: number[] = [];
  for (let s = 0; s < ringsIn.length - 1; s += 1) {
    const a = ringIdx[s]!;
    const b = ringIdx[s + 1]!;
    for (let i = 0; i < count; i += 1) {
      const j = (i + 1) % count;
      const tri = indices.length / 3;
      indices.push(a[i]!, a[j]!, b[i]!);
      indices.push(a[j]!, b[j]!, b[i]!);
      outerTriangles.push(tri, tri + 1);
    }
  }

  const capVertexSet = new Set<number>();
  const capTriangles: number[] = [];
  const cap = (slot: readonly number[], reverse: boolean, item: RingLoftRing): void => {
    let cx = 0;
    let cy = 0;
    let cz = 0;
    for (const idx of slot) {
      cx += positions[idx * 3]!;
      cy += positions[idx * 3 + 1]!;
      cz += positions[idx * 3 + 2]!;
    }
    cx /= slot.length;
    cy /= slot.length;
    cz /= slot.length;
    const centerIndex = positions.length / 3;
    positions.push(cx, cy, cz);
    uvs.push(ringU(item), tile === undefined ? 0.5 : 0.5 * (maxPerimeter / tile));
    capVertexSet.add(centerIndex);
    for (const idx of slot) capVertexSet.add(idx);
    for (let i = 0; i < slot.length; i += 1) {
      const j = (i + 1) % slot.length;
      const tri = indices.length / 3;
      if (reverse) indices.push(centerIndex, slot[j]!, slot[i]!);
      else indices.push(centerIndex, slot[i]!, slot[j]!);
      capTriangles.push(tri);
    }
  };
  if (capStart) cap(ringIdx[0]!, true, ringsIn[0]!);
  if (capEnd) cap(ringIdx[ringIdx.length - 1]!, false, ringsIn[ringsIn.length - 1]!);

  const geometry = new THREE.BufferGeometry();
  geometry.setAttribute("position", new THREE.Float32BufferAttribute(positions, 3));
  geometry.setAttribute("uv", new THREE.Float32BufferAttribute(uvs, 2));
  geometry.setIndex(indices);
  // 法线唯一出口：边相邻折痕合并（端盖隔离）→ 涂装保留法线。
  creaseNormalsByEdge(geometry, { creaseDeg: spec.crease ?? 45, capVertices: capVertexSet });
  let output = geometry;
  let mappedOuter = outerTriangles;
  let mappedCaps = capTriangles;
  if (spec.paint) {
    // paintGeometry 返回新的非索引几何（写入 color/aSurf 并过滤退化三角），必须接回返回值。
    // 过滤后三角顺序保持，仅剔除面积 <1e-11 的退化三角；按同一条件换算外壁/端盖段索引。
    const pos = geometry.getAttribute("position") as THREE.BufferAttribute;
    const idxAttr = geometry.getIndex()!;
    const oldTriCount = idxAttr.count / 3;
    const remap = new Int32Array(oldTriCount).fill(-1);
    let nextTri = 0;
    for (let t = 0; t < oldTriCount; t += 1) {
      const ia = idxAttr.getX(t * 3);
      const ib = idxAttr.getX(t * 3 + 1);
      const ic = idxAttr.getX(t * 3 + 2);
      const ax = pos.getX(ia), ay = pos.getY(ia), az = pos.getZ(ia);
      const e1x = pos.getX(ib) - ax, e1y = pos.getY(ib) - ay, e1z = pos.getZ(ib) - az;
      const e2x = pos.getX(ic) - ax, e2y = pos.getY(ic) - ay, e2z = pos.getZ(ic) - az;
      const area2 = Math.hypot(
        e1y * e2z - e1z * e2y,
        e1z * e2x - e1x * e2z,
        e1x * e2y - e1y * e2x,
      );
      if (area2 < 1e-11) continue;
      remap[t] = nextTri;
      nextTri += 1;
    }
    mappedOuter = outerTriangles.map((t) => remap[t] ?? -1).filter((t) => t >= 0);
    mappedCaps = capTriangles.map((t) => remap[t] ?? -1).filter((t) => t >= 0);
    output = paintGeometry(geometry, { ...spec.paint, crease: spec.crease ?? 45, keepNormals: true });
    geometry.dispose();
  }
  return {
    geometry: output,
    ringCount: ringsIn.length,
    ringSize: count,
    outerTriangles: mappedOuter,
    capTriangles: mappedCaps,
  };
}
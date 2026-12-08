/**
 * 板件局部坐标框架（Frame）。
 *
 * 为什么需要它：特征生成（瓦楞、板缝、防滑条、卷边）本质都是"在板面上按某个方向展开剖面、
 * 沿板法线起伏"。只要把每个零件先解出一个正交框架 `(u, t, v)`——u = 面内最长轴、
 * t = 板厚方向（朝内）、v = u × t——同一段生成代码就能覆盖全部朝向，
 * 不再需要"薄轴是 x / y / z 就分别写一段旋转"的特例堆叠。
 *
 * 朝向问题在 frame 这一层终结：上层只用 (u, t, v) 说话。
 */

import type { V3 } from "scene-framework-three";
import type { BoxPart } from "./details.js";

export interface PlateFrame {
  /** 板外表面中心（局部原点：profile 的 y=0 落在这里，向内侧长厚）。 */
  readonly origin: V3;
  /** 面内最长轴（剖面展开方向）。 */
  readonly u: V3;
  /** 板厚方向（由外表面指向板内）。 */
  readonly t: V3;
  /** 面内次长轴（挤出方向，= u × t，右手系）。 */
  readonly v: V3;
  /** 简短欧拉角（XYZ 固定轴顺序，与 solidSet 的 rotateX→Y→Z 一致）。 */
  readonly rot: readonly [number, number, number];
  readonly long: number;
  readonly short: number;
  readonly thick: number;
  /** vertical：竖板（侧板/端墙）；top/floor：卧板（顶板/地板）。 */
  readonly kind: "vertical" | "top" | "floor";
}

const AXIS: readonly V3[] = [
  [1, 0, 0],
  [0, 1, 0],
  [0, 0, 1],
];

const ANGLES = [0, Math.PI / 2, -Math.PI / 2, Math.PI];

type Mat3 = [number, number, number, number, number, number, number, number, number];

function rotX(a: number): Mat3 {
  const c = Math.cos(a);
  const s = Math.sin(a);
  return [1, 0, 0, 0, c, -s, 0, s, c];
}
function rotY(a: number): Mat3 {
  const c = Math.cos(a);
  const s = Math.sin(a);
  return [c, 0, s, 0, 1, 0, -s, 0, c];
}
function rotZ(a: number): Mat3 {
  const c = Math.cos(a);
  const s = Math.sin(a);
  return [c, -s, 0, s, c, 0, 0, 0, 1];
}

/** M = Rz · Ry · Rx，与 solidSet 的 rotateX → rotateY → rotateZ 顺序一致。 */
function compose(a: number, b: number, c: number): Mat3 {
  const mz = rotZ(c);
  const my = rotY(b);
  const mx = rotX(a);
  const out: number[] = [];
  const myx = mul(my, mx);
  const m = mul(mz, myx);
  return m;
}

function mul(a: Mat3, b: Mat3): Mat3 {
  const out = new Array<number>(9).fill(0);
  for (let row = 0; row < 3; row++) {
    for (let col = 0; col < 3; col++) {
      let sum = 0;
      for (let k = 0; k < 3; k++) sum += a[row * 3 + k]! * b[k * 3 + col]!;
      out[row * 3 + col] = sum;
    }
  }
  return out as Mat3;
}

/** 把列向量基 (u, t, v) 反解成欧拉角；所有板都是轴对齐盒，解必在 24 组里。 */
function eulerForBasis(u: V3, t: V3, v: V3): readonly [number, number, number] | null {
  const target: Mat3 = [u[0], t[0], v[0], u[1], t[1], v[1], u[2], t[2], v[2]];
  for (const a of ANGLES) {
    for (const b of ANGLES) {
      for (const c of ANGLES) {
        const m = compose(a, b, c);
        let same = true;
        for (let i = 0; i < 9; i++) {
          if (Math.abs(m[i]! - target[i]!) > 1e-6) {
            same = false;
            break;
          }
        }
        if (same) return [a, b, c];
      }
    }
  }
  return null;
}

/** 零件的整体包围盒中心（用来判"朝外"与顶/底）。 */
export function centerOf(parts: readonly BoxPart[]): V3 {
  let minY = Number.POSITIVE_INFINITY;
  let maxY = Number.NEGATIVE_INFINITY;
  let minX = Number.POSITIVE_INFINITY;
  let maxX = Number.NEGATIVE_INFINITY;
  let minZ = Number.POSITIVE_INFINITY;
  let maxZ = Number.NEGATIVE_INFINITY;
  for (const part of parts) {
    minX = Math.min(minX, part.pos[0]! - part.size[0]! / 2);
    maxX = Math.max(maxX, part.pos[0]! + part.size[0]! / 2);
    minY = Math.min(minY, part.pos[1]! - part.size[1]! / 2);
    maxY = Math.max(maxY, part.pos[1]! + part.size[1]! / 2);
    minZ = Math.min(minZ, part.pos[2]! - part.size[2]! / 2);
    maxZ = Math.max(maxZ, part.pos[2]! + part.size[2]! / 2);
  }
  return [(minX + maxX) / 2, (minY + maxY) / 2, (minZ + maxZ) / 2];
}

export interface FrameOptions {
  /** 板厚上限（米）：超过就不是板了。 */
  readonly maxThick?: number;
  /** 面内长边/短边下限（米）。 */
  readonly minLong?: number;
  readonly minShort?: number;
}

/** 解出板框架；不是"够大够薄"的板就返回 null。 */
export function plateFrameOf(part: BoxPart, center: V3, options: FrameOptions = {}): PlateFrame | null {
  const maxThick = options.maxThick ?? 0.08;
  const minLong = options.minLong ?? 1.4;
  const minShort = options.minShort ?? 0.8;

  const size = part.size;
  const thin = (size[0] <= size[1] && size[0] <= size[2] ? 0 : size[1] <= size[2] ? 1 : 2) as 0 | 1 | 2;
  const longAxis = (size[0] >= size[1] && size[0] >= size[2] ? 0 : size[1] >= size[2] ? 1 : 2) as 0 | 1 | 2;
  const shortAxis = (3 - thin - longAxis) as 0 | 1 | 2;
  const thick = size[thin]!;
  if (thick > maxThick) return null;
  if (size[longAxis]! < minLong || size[shortAxis]! < minShort) return null;

  // 朝外：竖板取"离整体中心更远"的一侧；卧板按上下判顶/底。
  const kind: PlateFrame["kind"] = thin === 1 ? (part.pos[1]! >= center[1] ? "top" : "floor") : "vertical";
  const outward = thin === 1
    ? (part.pos[1]! >= center[1] ? 1 : -1)
    : (part.pos[thin]! >= center[thin]! ? 1 : -1);
  const n: V3 = [AXIS[thin]![0] * outward, AXIS[thin]![1] * outward, AXIS[thin]![2] * outward];
  const origin: V3 = [
    part.pos[0]! + n[0] * (thick / 2),
    part.pos[1]! + n[1] * (thick / 2),
    part.pos[2]! + n[2] * (thick / 2),
  ];
  const t: V3 = [-n[0], -n[1], -n[2]];
  const u: V3 = AXIS[longAxis]!;
  // v = u × t：保证 (u, t, v) 是右手系，挤出方向自然落在面内。
  const v: V3 = [
    u[1] * t[2] - u[2] * t[1],
    u[2] * t[0] - u[0] * t[2],
    u[0] * t[1] - u[1] * t[0],
  ];
  const rot = eulerForBasis(u, t, v);
  if (!rot) return null;

  return {
    origin,
    u,
    t,
    v,
    rot,
    long: size[longAxis]!,
    short: size[shortAxis]!,
    thick,
    kind,
  };
}

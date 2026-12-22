/**
 * 实体内核 · 连续墙环 `wallRing`：矩形墙体按厚度生成**一体闭合墙环实体**（转角斜接共享角线，不拼板）。
 *
 * 局部坐标：矩形居中于原点，x ∈ [−W/2, W/2]、z ∈ [−D/2, D/2]、y ∈ [0, height]。
 * 四个面（front = +Z / back = −Z / right = +X / left = −X）的外皮共同围成外环、内皮围成内环；
 * 洞口是墙环面的**真孔**：外墙皮与内皮同位置开洞，洞口四周生成贯穿墙厚的侧壁（垛 / 窗台 / 过梁）。
 * `s` 沿「从室外看该面从左到右」量：front 沿 +X（从 x=−W/2 起）、back 沿 −X（从 x=+W/2 起）、
 * right 沿 −Z（从 z=+D/2 起）、left 沿 +Z（从 z=−D/2 起）；洞口须距转角 ≥ thickness。
 * `sill = 0` 的门洞贴地切穿墙环：底皮在该段断开（门槛处无墙体），断面由两侧垛壁闭合；
 * 洞口顶到墙顶（`sill + h = height`）时顶皮同理断开。
 */

import { SolidMeshBuilder } from "./mesh.js";
import type { SolidBuildOptions, SolidMesh, Vec3 } from "./types.js";

export type WallFace = "front" | "back" | "right" | "left";

export interface WallOpening {
  readonly face: WallFace;
  /** 洞口左缘沿该面「外看从左到右」的距离（米）。 */
  readonly s: number;
  /** 洞宽（米）。 */
  readonly w: number;
  /** 洞高（米）。 */
  readonly h: number;
  /** 窗台高（米）；门洞为 0。 */
  readonly sill: number;
}

export interface WallRingOptions extends SolidBuildOptions {
  /** 墙高（米），y ∈ [0, height]。 */
  readonly height: number;
  /** 洞口列表（真孔 + 侧壁）。 */
  readonly openings?: readonly WallOpening[];
  /** 转角方式：仅 `'miter'`（连续一体墙环，转角共享角线）。 */
  readonly corner?: "miter";
}

const WALL_FACES: readonly WallFace[] = ["front", "back", "right", "left"];

interface FaceDef {
  readonly length: number;
  readonly normal: Vec3;
  readonly uDir: Vec3;
  readonly origin: Vec3;
}

function faceDefs(width: number, depth: number): Record<WallFace, FaceDef> {
  const hw = width / 2;
  const hd = depth / 2;
  return {
    front: { length: width, normal: [0, 0, 1], uDir: [1, 0, 0], origin: [-hw, 0, hd] },
    back: { length: width, normal: [0, 0, -1], uDir: [-1, 0, 0], origin: [hw, 0, -hd] },
    right: { length: depth, normal: [1, 0, 0], uDir: [0, 0, -1], origin: [hw, 0, hd] },
    left: { length: depth, normal: [-1, 0, 0], uDir: [0, 0, 1], origin: [-hw, 0, -hd] },
  };
}

const EPS = 1e-9;

function uniqueSorted(values: readonly number[]): number[] {
  const sorted = [...values].sort((a, b) => a - b);
  const out: number[] = [];
  for (const v of sorted) {
    if (out.length === 0 || v - (out[out.length - 1] as number) > EPS) out.push(v);
  }
  return out;
}

/**
 * 生成连续墙环实体。
 * @param rect 墙环外轮廓 `{ width, depth }`（米，居中于原点）
 * @param thickness 墙厚（米）
 * @param options 高度 / 洞口 / 材质槽 / 硬边角
 */
export function wallRing(
  rect: { readonly width: number; readonly depth: number },
  thickness: number,
  options: WallRingOptions,
): SolidMesh {
  const { width, depth } = rect;
  const height = options.height;
  const t = thickness;
  for (const [label, value] of [
    ["width", width],
    ["depth", depth],
    ["thickness", t],
    ["height", height],
  ] as const) {
    if (!(typeof value === "number") || !Number.isFinite(value) || value <= 0) {
      throw new Error(`wallRing: ${label} 必须为正有限数，当前 ${String(value)}`);
    }
  }
  if (t * 2 >= Math.min(width, depth)) {
    throw new Error(`wallRing: 墙厚 ${t} 过大，须小于短边的一半（${Math.min(width, depth) / 2}）`);
  }
  if (options.corner !== undefined && options.corner !== "miter") {
    throw new Error(`wallRing: corner 只支持 'miter'，当前 ${String(options.corner)}`);
  }
  const faces = faceDefs(width, depth);
  const openings = options.openings ?? [];
  const byFace: Record<WallFace, WallOpening[]> = { front: [], back: [], right: [], left: [] };
  for (const op of openings) {
    const face = faces[op.face];
    if (!face) throw new Error(`wallRing: 未登记墙面 "${String(op.face)}"`);
    if (!(op.w > 0) || !(op.h > 0)) throw new Error(`wallRing: 洞口 w/h 必须为正（face=${op.face}）`);
    if (!(op.sill >= 0) || op.sill + op.h > height + EPS) {
      throw new Error(`wallRing: 洞口超出墙高（face=${op.face} sill=${op.sill} h=${op.h} height=${height}）`);
    }
    if (op.s < t - EPS || op.s + op.w > face.length - t + EPS) {
      throw new Error(`wallRing: 洞口须距转角 ≥ wall thickness ${t}（face=${op.face} s=${op.s} w=${op.w} L=${face.length}）`);
    }
    byFace[op.face].push(op);
  }
  // 同面孔洞不得重叠
  for (const f of WALL_FACES) {
    const list = byFace[f];
    for (let i = 0; i < list.length; i++) {
      for (let j = i + 1; j < list.length; j++) {
        const a = list[i] as WallOpening;
        const b = list[j] as WallOpening;
        const xOverlap = a.s < b.s + b.w - EPS && b.s < a.s + a.w - EPS;
        const yOverlap = a.sill < b.sill + b.h - EPS && b.sill < a.sill + a.h - EPS;
        if (xOverlap && yOverlap) throw new Error(`wallRing: 面 ${f} 的洞口重叠`);
      }
    }
  }

  // 全局 y 断点：所有面的水平断点取并集，保证四面共用转角竖边的顶点完全一致
  const ys = uniqueSorted([0, height, ...openings.flatMap((op) => [op.sill, op.sill + op.h])]);
  const builder = new SolidMeshBuilder();

  const pointAt = (face: WallFace, u: number, y: number, inset: number): number => {
    const def = faces[face];
    const x = def.origin[0] + def.uDir[0] * u + def.normal[0] * -inset;
    const z = def.origin[2] + def.uDir[2] * u + def.normal[2] * -inset;
    return builder.vertex(x, y, z);
  };
  const normalAt = (face: WallFace): Vec3 => faces[face].normal;
  const neg = (v: Vec3): Vec3 => [-v[0], -v[1], -v[2]];

  for (const face of WALL_FACES) {
    const def = faces[face];
    const L = def.length;
    const ops = byFace[face];
    const holeX = ops.flatMap((op) => [op.s, op.s + op.w]);
    const xsOuter = uniqueSorted([0, t, L - t, L, ...holeX]);
    const xsInner = xsOuter.filter((u) => u >= t - EPS && u <= L - t + EPS);
    const inHole = (u: number, y: number): boolean =>
      ops.some((op) => u > op.s + EPS && u < op.s + op.w - EPS && y > op.sill + EPS && y < op.sill + op.h - EPS);

    // 外皮 / 内皮面片：按全局断点网格切格，孔格跳过
    const emitPlane = (xs: readonly number[], inset: number, normal: Vec3): void => {
      for (let i = 0; i + 1 < xs.length; i++) {
        const u0 = xs[i] as number;
        const u1 = xs[i + 1] as number;
        for (let j = 0; j + 1 < ys.length; j++) {
          const y0 = ys[j] as number;
          const y1 = ys[j + 1] as number;
          if (inHole((u0 + u1) / 2, (y0 + y1) / 2)) continue;
          const a = pointAt(face, u0, y0, inset);
          const b = pointAt(face, u1, y0, inset);
          const c = pointAt(face, u1, y1, inset);
          const d = pointAt(face, u0, y1, inset);
          builder.polygon([a, b, c, d], normal);
        }
      }
    };
    emitPlane(xsOuter, 0, normalAt(face));
    emitPlane(xsInner, t, neg(normalAt(face)));

    // 洞口侧壁：垛（±u 方向）/ 窗台（+y）/ 过梁（−y）
    const uVec: Vec3 = def.uDir;
    for (const op of ops) {
      const u0 = op.s;
      const u1 = op.s + op.w;
      const y0 = op.sill;
      const y1 = op.sill + op.h;
      // 左右垛按全局 y 断点分段（与外墙皮 / 内皮的孔边顶点严格一致，避免 T 形接缝）
      const yBounds = ys.filter((y) => y >= y0 - EPS && y <= y1 + EPS);
      for (let i = 0; i + 1 < yBounds.length; i++) {
        const ya = yBounds[i] as number;
        const yb = yBounds[i + 1] as number;
        // 左垛（洞口左缘，法线指向洞内 +u）
        builder.polygon(
          [
            pointAt(face, u0, ya, 0),
            pointAt(face, u0, ya, t),
            pointAt(face, u0, yb, t),
            pointAt(face, u0, yb, 0),
          ],
          uVec,
        );
        // 右垛（法线 −u）
        builder.polygon(
          [
            pointAt(face, u1, ya, 0),
            pointAt(face, u1, ya, t),
            pointAt(face, u1, yb, t),
            pointAt(face, u1, yb, 0),
          ],
          [-uVec[0], -uVec[1], -uVec[2]],
        );
      }
      // 窗台顶面（sill = 0 时无底口面，墙环底皮连续穿过门洞）
      if (y0 > EPS) {
        builder.polygon(
          [
            pointAt(face, u0, y0, 0),
            pointAt(face, u1, y0, 0),
            pointAt(face, u1, y0, t),
            pointAt(face, u0, y0, t),
          ],
          [0, 1, 0],
        );
      }
      // 过梁底面（洞口顶到墙顶时无过梁面，墙环顶皮连续穿过洞口）
      if (y1 < height - EPS) {
        builder.polygon(
          [
            pointAt(face, u0, y1, 0),
            pointAt(face, u1, y1, 0),
            pointAt(face, u1, y1, t),
            pointAt(face, u0, y1, t),
          ],
          [0, -1, 0],
        );
      }
    }

    // 顶皮 / 底皮：按外皮与内皮断点的并集拉链，转角处自然收成斜接三角（外角点→内角点）
    const uAll = uniqueSorted([...xsOuter, ...xsInner]);
    const clampU = (u: number): number => Math.min(L - t, Math.max(t, u));
    for (const y of [0, height]) {
      const capNormal: Vec3 = [0, y === 0 ? -1 : 1, 0];
      // 门洞贴地（sill=0）/ 洞口顶到墙顶时，墙环在该段被整个切穿：顶皮 / 底皮对应区间断开，
      // 断面由洞口侧壁（垛 / 过梁）闭合（若仍铺底皮会与侧壁共边形成 3 面非流形边）
      const isSkipped = (ua: number, ub: number): boolean =>
        ops.some((op) => {
          const flush = y === 0 ? op.sill <= EPS : op.sill + op.h >= height - EPS;
          return flush && ua >= op.s - EPS && ub <= op.s + op.w + EPS;
        });
      for (let i = 0; i + 1 < uAll.length; i++) {
        const ua = uAll[i] as number;
        const ub = uAll[i + 1] as number;
        if (isSkipped(ua, ub)) continue;
        const ia = clampU(ua);
        const ib = clampU(ub);
        const oA = pointAt(face, ua, y, 0);
        const oB = pointAt(face, ub, y, 0);
        if (Math.abs(ia - ib) <= EPS) {
          builder.polygon([oA, oB, pointAt(face, ia, y, t)], capNormal);
        } else {
          builder.polygon([oA, oB, pointAt(face, ib, y, t), pointAt(face, ia, y, t)], capNormal);
        }
      }
    }
  }
  return builder.build(options);
}
/**
 * 实体内核 · 扫掠 `sweep`：闭合截面沿折线路径扫掠成闭合实体（梁枋 / 曲脊 / 檐口 / 栏杆）。
 *
 * - `section`：局部 2D 截面 `[x(横向), y(向上)]`（米），自动统一为逆时针；
 * - `path`：路径点 `[x, y, z]`；`closed=true` 时首尾相连（环状路径，无端盖）；
 * - 每个路径点取平均切线构造斜接标架：`side = normalize(t × up)`，`localUp = side × t`；
 * - 开放路径默认两端封盖（`cap:false` 可关）；纯函数、零 THREE、米制 UV、`SolidMeshBuilder` 焊接。
 */

import { SolidMeshBuilder } from "./mesh.js";
import type { SolidBuildOptions, SolidMesh, SolidVec2, Vec3 } from "./types.js";
import { signedArea, triangulatePolygon } from "./triangulate2d.js";

export interface SweepOptions extends SolidBuildOptions {
  /** 路径是否首尾相连，默认 false。 */
  readonly closed?: boolean;
  /** 开放路径是否封端盖，默认 true；`closed=true` 时忽略。 */
  readonly cap?: boolean;
  /** 转角标架：`miter`（平均切线，默认）/ `cut`（沿用入边切线）。 */
  readonly miter?: "miter" | "cut";
}

const UP: Vec3 = [0, 1, 0];
const FALLBACK_AXIS: Vec3 = [0, 0, 1];
const FALLBACK_SIDE: Vec3 = [1, 0, 0];

const sub = (a: Vec3, b: Vec3): Vec3 => [a[0] - b[0], a[1] - b[1], a[2] - b[2]];
const add = (a: Vec3, b: Vec3): Vec3 => [a[0] + b[0], a[1] + b[1], a[2] + b[2]];
const scale = (a: Vec3, s: number): Vec3 => [a[0] * s, a[1] * s, a[2] * s];
const cross = (a: Vec3, b: Vec3): Vec3 => [
  a[1] * b[2] - a[2] * b[1],
  a[2] * b[0] - a[0] * b[2],
  a[0] * b[1] - a[1] * b[0],
];
const len = (a: Vec3): number => Math.hypot(a[0], a[1], a[2]);
function normalize(a: Vec3): Vec3 {
  const l = len(a);
  if (l <= 1e-12) return [0, 0, 0];
  return [a[0] / l, a[1] / l, a[2] / l];
}

interface Frame {
  readonly origin: Vec3;
  readonly tangent: Vec3;
  readonly side: Vec3;
  readonly localUp: Vec3;
}

function frameAt(path: readonly Vec3[], index: number, closed: boolean, miter: "miter" | "cut"): Frame {
  const n = path.length;
  const cur = path[index]!;
  const prev = path[closed ? (index - 1 + n) % n : Math.max(0, index - 1)]!;
  const next = path[closed ? (index + 1) % n : Math.min(n - 1, index + 1)]!;
  const tPrev = normalize(sub(cur, prev));
  const tNext = normalize(sub(next, cur));
  let tangent: Vec3;
  if (index === 0 && !closed) tangent = tNext;
  else if (index === n - 1 && !closed) tangent = tPrev;
  else if (miter === "cut") tangent = len(tPrev) > 0 ? tPrev : tNext;
  else {
    const sum = add(tPrev, tNext);
    tangent = len(sum) > 1e-9 ? normalize(sum) : len(tPrev) > 0 ? tPrev : tNext;
  }
  if (len(tangent) <= 1e-9) throw new Error(`sweep: 路径第 ${index} 点切向量退化`);

  let side = normalize(cross(tangent, UP));
  if (len(side) <= 1e-9) side = normalize(cross(tangent, FALLBACK_AXIS));
  if (len(side) <= 1e-9) side = normalize(cross(tangent, FALLBACK_SIDE));
  if (len(side) <= 1e-9) side = [1, 0, 0];
  const localUp = normalize(cross(side, tangent));
  return { origin: cur, tangent, side, localUp };
}

function pointOnFrame(f: Frame, p: SolidVec2): Vec3 {
  return [
    f.origin[0] + f.side[0] * p[0] + f.localUp[0] * p[1],
    f.origin[1] + f.side[1] * p[0] + f.localUp[1] * p[1],
    f.origin[2] + f.side[2] * p[0] + f.localUp[2] * p[1],
  ];
}

/** 闭合截面沿折线路径扫掠为实体（开放路径默认两端封盖）。 */
export function sweep(
  section: readonly SolidVec2[],
  path: readonly Vec3[],
  options: SweepOptions = {},
): SolidMesh {
  if (!Array.isArray(section) || section.length < 3) {
    throw new Error(`sweep: 截面至少需要 3 个顶点，当前 ${Array.isArray(section) ? section.length : String(section)}`);
  }
  for (const p of section) {
    if (!Number.isFinite(p[0]) || !Number.isFinite(p[1])) throw new Error("sweep: 截面存在非有限坐标");
  }
  const closed = options.closed === true;
  const minPath = closed ? 3 : 2;
  if (!Array.isArray(path) || path.length < minPath) {
    throw new Error(`sweep: ${closed ? "闭合" : "开放"}路径至少需要 ${minPath} 个点，当前 ${Array.isArray(path) ? path.length : String(path)}`);
  }
  for (let i = 0; i < path.length; i++) {
    const p = path[i]!;
    if (!Number.isFinite(p[0]) || !Number.isFinite(p[1]) || !Number.isFinite(p[2])) {
      throw new Error(`sweep: 路径第 ${i} 点存在非有限坐标`);
    }
  }
  const pts = signedArea(section) >= 0 ? [...section] : [...section].reverse();
  const count = pts.length;
  const miter = options.miter === "cut" ? "cut" : "miter";
  const frames = path.map((_, i) => frameAt(path, i, closed, miter));

  const builder = new SolidMeshBuilder();
  const rings: number[][] = frames.map((f) =>
    pts.map((p) => {
      const q = pointOnFrame(f, p);
      return builder.vertex(q[0], q[1], q[2]);
    }),
  );

  // 侧壁：按局部截面逆时针，外法线 = side*dy - localUp*dx
  const sideCount = closed ? path.length : path.length - 1;
  for (let i = 0; i < sideCount; i++) {
    const k = (i + 1) % path.length;
    const f = frames[i]!;
    for (let j = 0; j < count; j++) {
      const j2 = (j + 1) % count;
      const a = pts[j]!;
      const b = pts[j2]!;
      const dx = b[0] - a[0];
      const dy = b[1] - a[1];
      const n = normalize(add(scale(f.side, dy), scale(f.localUp, -dx)));
      builder.polygon([rings[i]![j]!, rings[i]![j2]!, rings[k]![j2]!, rings[k]![j]!], n);
    }
  }

  // 端盖（仅开放路径）：直接复用端环顶点，按三角化索引连面
  if (!closed && options.cap !== false) {
    const tri = triangulatePolygon(pts, []);
    const capIndex = (ringIdx: number, point: SolidVec2): number => {
      let best = 0;
      let bestD = Infinity;
      for (let j = 0; j < count; j++) {
        const d = Math.hypot(pts[j]![0] - point[0], pts[j]![1] - point[1]);
        if (d < bestD) {
          bestD = d;
          best = j;
        }
      }
      return rings[ringIdx]![best]!;
    };
    for (let t = 0; t < tri.triangles.length; t += 3) {
      const p0 = tri.points[tri.triangles[t]!]!;
      const p1 = tri.points[tri.triangles[t + 1]!]!;
      const p2 = tri.points[tri.triangles[t + 2]!]!;
      builder.triangle(
        capIndex(0, p0),
        capIndex(0, p1),
        capIndex(0, p2),
        scale(frames[0]!.tangent, -1),
      );
      const last = path.length - 1;
      builder.triangle(
        capIndex(last, p0),
        capIndex(last, p1),
        capIndex(last, p2),
        frames[last]!.tangent,
      );
    }
  }

  return builder.build(options);
}
/**
 * 实体内核 · 带孔多边形三角化（耳切 + 暴力可见桥接，纯函数、零依赖）。
 *
 * 输入外环（任意绕序）+ 若干孔环；输出合并点表与三角索引（索引指向合并点表）。
 * 外环统一为逆时针、孔环统一为顺时针；孔通过「可见桥」并入外环后做耳切，
 * 桥接管脚点以重复坐标出现，耳切判定按**严格内部**判定点是否落在耳三角内。
 */

import type { SolidVec2 } from "./types.js";

const EPS = 1e-12;

export interface Triangulation2D {
  /** 合并点表：外环在前，孔环按入参顺序在后。 */
  readonly points: readonly SolidVec2[];
  /** 三角索引（长度 = 三角数 × 3），绕序与输入外环一致（外环逆时针 → 三角逆时针）。 */
  readonly triangles: readonly number[];
}

const cross = (a: SolidVec2, b: SolidVec2, c: SolidVec2): number => (b[0] - a[0]) * (c[1] - a[1]) - (b[1] - a[1]) * (c[0] - a[0]);

/** 多边形有向面积（鞋带公式；逆时针为正）。 */
export function signedArea(points: readonly SolidVec2[]): number {
  let sum = 0;
  for (let i = 0; i < points.length; i++) {
    const a = points[i] as SolidVec2;
    const b = points[(i + 1) % points.length] as SolidVec2;
    sum += a[0] * b[1] - b[0] * a[1];
  }
  return sum / 2;
}

function cleanRing(points: readonly SolidVec2[]): SolidVec2[] {
  const out: SolidVec2[] = [];
  for (const p of points) {
    const last = out[out.length - 1];
    if (last && Math.hypot(p[0] - last[0], p[1] - last[1]) <= 1e-9) continue;
    out.push([p[0], p[1]]);
  }
  const first = out[0];
  const last = out[out.length - 1];
  if (out.length > 1 && first && last && Math.hypot(first[0] - last[0], first[1] - last[1]) <= 1e-9) out.pop();
  return out;
}

function orient(points: readonly SolidVec2[], ccw: boolean): SolidVec2[] {
  const area = signedArea(points);
  return (area >= 0) === ccw ? [...points] : [...points].reverse();
}

function pointInRingEvenOdd(p: SolidVec2, ring: readonly SolidVec2[]): boolean {
  let inside = false;
  const n = ring.length;
  for (let i = 0, j = n - 1; i < n; j = i++) {
    const a = ring[i] as SolidVec2;
    const b = ring[j] as SolidVec2;
    const hit = a[1] > p[1] !== b[1] > p[1] && p[0] < ((b[0] - a[0]) * (p[1] - a[1])) / (b[1] - a[1]) + a[0];
    if (hit) inside = !inside;
  }
  return inside;
}

/** 两线段是否「严格相交」（不含共享端点 / 端点在线上 / 共线）。 */
function properlyIntersect(a: SolidVec2, b: SolidVec2, c: SolidVec2, d: SolidVec2): boolean {
  const d1 = cross(a, b, c);
  const d2 = cross(a, b, d);
  const d3 = cross(c, d, a);
  const d4 = cross(c, d, b);
  return ((d1 > EPS && d2 < -EPS) || (d1 < -EPS && d2 > EPS)) && ((d3 > EPS && d4 < -EPS) || (d3 < -EPS && d4 > EPS));
}

/** 点 p 是否严格落在线段 ab 内部（不含端点）。 */
function onSegmentStrict(a: SolidVec2, b: SolidVec2, p: SolidVec2): boolean {
  if (Math.abs(cross(a, b, p)) > 1e-9) return false;
  const dot = (p[0] - a[0]) * (b[0] - a[0]) + (p[1] - a[1]) * (b[1] - a[1]);
  const len2 = (b[0] - a[0]) ** 2 + (b[1] - a[1]) ** 2;
  return dot > 1e-12 && dot < len2 - 1e-12;
}

function pointsEqual(a: SolidVec2, b: SolidVec2): boolean {
  return Math.hypot(a[0] - b[0], a[1] - b[1]) <= 1e-9;
}

/** 桥接段 ov→hv 是否在 ring 内部可见（不与环边严格相交、不穿过顶点、中点落在环内）。 */
function bridgeVisible(ov: SolidVec2, hv: SolidVec2, ring: readonly SolidVec2[], otherHoles: readonly (readonly SolidVec2[])[]): boolean {
  const n = ring.length;
  for (let i = 0; i < n; i++) {
    const a = ring[i] as SolidVec2;
    const b = ring[(i + 1) % n] as SolidVec2;
    if (pointsEqual(a, ov) || pointsEqual(b, ov)) continue;
    if (properlyIntersect(ov, hv, a, b)) return false;
    if (onSegmentStrict(ov, hv, a)) return false;
  }
  const mid: SolidVec2 = [(ov[0] + hv[0]) / 2, (ov[1] + hv[1]) / 2];
  if (!pointInRingEvenOdd(mid, ring)) return false;
  for (const hole of otherHoles) {
    const m = hole.length;
    if (pointInRingEvenOdd(mid, hole)) return false;
    for (let i = 0; i < m; i++) {
      const a = hole[i] as SolidVec2;
      const b = hole[(i + 1) % m] as SolidVec2;
      if (properlyIntersect(ov, hv, a, b)) return false;
      if (onSegmentStrict(ov, hv, a)) return false;
    }
  }
  return true;
}

interface RingPoint {
  readonly p: SolidVec2;
  readonly orig: number;
}

/**
 * 三角化带孔多边形：`outer` 外环 + `holes` 孔环（全部为平面点，米）。
 * 外环 / 孔环绕序任意；无法完成时抛 Error（调用方应视为输入退化）。
 */
export function triangulatePolygon(outer: readonly SolidVec2[], holes: readonly (readonly SolidVec2[])[] = []): Triangulation2D {
  const cleanOuter = orient(cleanRing(outer), true);
  if (cleanOuter.length < 3) throw new Error("triangulatePolygon: 外环点数不足 3");
  const points: SolidVec2[] = [...cleanOuter];
  const cleanHoles: { ring: SolidVec2[]; offset: number }[] = [];
  for (const hole of holes) {
    const ring = orient(cleanRing(hole), false);
    if (ring.length < 3) continue;
    cleanHoles.push({ ring, offset: points.length });
    for (const p of ring) points.push(p);
  }

  // 桥接：孔按最大 x 从大到小处理（右→左，减少与已并入桥的交叉）
  const holeOrder = cleanHoles
    .map((h) => ({ ...h, maxX: Math.max(...h.ring.map((p) => p[0])) }))
    .sort((a, b) => b.maxX - a.maxX);

  const ring: RingPoint[] = cleanOuter.map((p, i) => ({ p, orig: i }));
  for (let hi = 0; hi < holeOrder.length; hi++) {
    const hole = holeOrder[hi] as { ring: SolidVec2[]; offset: number };
    const remainingHoles = holeOrder.slice(hi + 1).map((h) => h.ring);
    let best: { ringIndex: number; holeIndex: number; dist: number } | null = null;
    for (let ri = 0; ri < ring.length; ri++) {
      const rp = (ring[ri] as RingPoint).p;
      for (let hj = 0; hj < hole.ring.length; hj++) {
        const hp = hole.ring[hj] as SolidVec2;
        const dist = Math.hypot(rp[0] - hp[0], rp[1] - hp[1]);
        if (best && dist >= best.dist) continue;
        const ringFlat = ring.map((node) => node.p);
        if (!bridgeVisible(rp, hp, ringFlat, remainingHoles)) continue;
        best = { ringIndex: ri, holeIndex: hj, dist };
      }
    }
    if (!best) throw new Error("triangulatePolygon: 找不到孔与外环之间的可见桥");
    const holeWalk: RingPoint[] = [];
    for (let k = 0; k < hole.ring.length; k++) {
      const idx = (best.holeIndex + k) % hole.ring.length;
      holeWalk.push({ p: hole.ring[idx] as SolidVec2, orig: hole.offset + idx });
    }
    const entry = ring[best.ringIndex] as RingPoint;
    const exit = { p: entry.p, orig: entry.orig };
    ring.splice(
      best.ringIndex + 1,
      0,
      ...holeWalk,
      { p: holeWalk[0]!.p, orig: holeWalk[0]!.orig },
      exit,
    );
  }

  // 耳切
  const triangles: number[] = [];
  let list = ring;
  let guard = 0;
  const maxGuard = Math.max(64, list.length * list.length * 2);
  while (list.length > 3 && guard < maxGuard) {
    guard += 1;
    let clipped = false;
    for (let i = 0; i < list.length; i++) {
      const a = list[(i + list.length - 1) % list.length] as RingPoint;
      const b = list[i] as RingPoint;
      const c = list[(i + 1) % list.length] as RingPoint;
      if (cross(a.p, b.p, c.p) <= EPS) continue;
      let blocked = false;
      for (let k = 0; k < list.length; k++) {
        const q = list[k] as RingPoint;
        if (q === a || q === b || q === c) continue;
        if (pointsEqual(q.p, a.p) || pointsEqual(q.p, b.p) || pointsEqual(q.p, c.p)) continue;
        // 严格内部或落在耳三角边上（含对角线上串点）都算阻挡，避免切出穿出多边形的耳
        const onOrInside =
          cross(a.p, b.p, q.p) >= -1e-9 && cross(b.p, c.p, q.p) >= -1e-9 && cross(c.p, a.p, q.p) >= -1e-9;
        if (onOrInside) {
          blocked = true;
          break;
        }
      }
      if (blocked) continue;
      triangles.push(a.orig, b.orig, c.orig);
      list.splice(i, 1);
      clipped = true;
      break;
    }
    if (!clipped) {
      // 无耳可切：剔除一个共线 / 重合顶点（不产退化三角）
      let removed = false;
      for (let i = 0; i < list.length; i++) {
        const a = list[(i + list.length - 1) % list.length] as RingPoint;
        const b = list[i] as RingPoint;
        const c = list[(i + 1) % list.length] as RingPoint;
        if (Math.abs(cross(a.p, b.p, c.p)) <= EPS) {
          list.splice(i, 1);
          removed = true;
          break;
        }
      }
      if (!removed) throw new Error("triangulatePolygon: 耳切失败（多边形自交或桥接异常）");
    }
  }
  if (list.length === 3) {
    const [a, b, c] = list as [RingPoint, RingPoint, RingPoint];
    if (cross(a.p, b.p, c.p) > EPS) triangles.push(a.orig, b.orig, c.orig);
  }
  return { points, triangles };
}
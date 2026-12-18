/**
 * 几何内核 · 屋顶线族（屋顶框架 R2 线导出）。
 *
 * 从坡面拓扑导出构造层要挂的宿主线：
 * - `eave`：每条檐边（只在坡面最底段导一次，举折不重复出檐）；
 * - `ridge`：正脊线（只取坡面顶段；攒尖 / 尖顶长度为 0 不导）；
 * - `hip`：相邻坡面共享的斜交线（戗脊 / 垂脊 / 隅脊）；只被单个坡面拥有的侧边归 `gable-edge`（山面 / 破风）；
 * - `corner`：檐角点（两条檐线交点带左右手，单檐端按起止手性补齐）。
 *
 * 全部带外法向、标高函数与落位朝向；纯函数、零 THREE、零随机。
 */

import { yawOfDirection, type PlacementFrame, type Vec2 } from './frame.js';
import type { RoofPlane } from './roof.js';

const EPS = 1e-9;

export type RoofLineKind = 'eave' | 'ridge' | 'hip' | 'valley' | 'corner' | 'gable-edge' | 'plane';

export interface RoofLine {
  readonly id: string;
  readonly kind: RoofLineKind;
  readonly planeId?: string;
  readonly start: Vec2;
  readonly end: Vec2;
  /** 平面投影长度（米）；角点为 0。 */
  readonly length: number;
  /** 起点 / 终点标高（米）。 */
  readonly yStart: number;
  readonly yEnd: number;
  /** 外法向（单位向量；檐线朝外、脊 / 斜脊朝屋外、角点为外角平分线）。 */
  readonly normal: Vec2;
  /** 斜脊 / 山边俯仰（弧度）；檐线 / 正脊缺省。 */
  readonly pitch?: number;
  /** 檐角手性：L 左手 / R 右手（成对件按此取 *_L / *_R）。 */
  readonly hand?: 'L' | 'R';
  /** 显式朝向角（角点用外法向；缺省由起止方向算）。 */
  readonly yaw?: number;
}

interface SideEdgeRec {
  readonly a: Vec2;
  readonly b: Vec2;
  /** a 端 / b 端标高与所属坡面。 */
  readonly ya: number;
  readonly yb: number;
  readonly plane: RoofPlane;
  count: number;
}

function round6(n: number): number {
  return Math.round(n * 1e6) / 1e6;
}

function pointKey(p: Vec2): string {
  return `${round6(p.u)},${round6(p.v)}`;
}

function edgeKey(a: Vec2, b: Vec2): string {
  const ka = pointKey(a);
  const kb = pointKey(b);
  return ka <= kb ? `${ka}|${kb}` : `${kb}|${ka}`;
}

function sub(a: Vec2, b: Vec2): Vec2 {
  return { u: a.u - b.u, v: a.v - b.v };
}

function add(a: Vec2, b: Vec2): Vec2 {
  return { u: a.u + b.u, v: a.v + b.v };
}

function scale(a: Vec2, k: number): Vec2 {
  return { u: a.u * k, v: a.v * k };
}

function dot(a: Vec2, b: Vec2): number {
  return a.u * b.u + a.v * b.v;
}

function norm(a: Vec2): number {
  return Math.hypot(a.u, a.v);
}

function normalized(a: Vec2): Vec2 {
  const n = norm(a);
  return n <= EPS ? { u: 0, v: 0 } : { u: a.u / n, v: a.v / n };
}

/** 二维"左法向"（把向量逆时针转 90°）。 */
function perp(a: Vec2): Vec2 {
  return { u: -a.v, v: a.u };
}

function midpoint(a: Vec2, b: Vec2): Vec2 {
  return { u: (a.u + b.u) / 2, v: (a.v + b.v) / 2 };
}

/** 把法向翻到背离 interiorRef 的一侧。 */
function outwardNormal(start: Vec2, end: Vec2, interiorRef: Vec2): Vec2 {
  const dir = normalized(sub(end, start));
  let n = perp(dir);
  const toInterior = sub(interiorRef, midpoint(start, end));
  if (dot(n, toInterior) > 0) n = scale(n, -1);
  return n;
}

/** 线的第 s 米处（0..length）沿外法向偏移 out 的平面点。 */
export function linePoint(line: RoofLine, s: number, out = 0): Vec2 {
  const frac = line.length <= EPS ? 0 : Math.min(1, Math.max(0, s / line.length));
  const p = {
    u: line.start.u + (line.end.u - line.start.u) * frac,
    v: line.start.v + (line.end.v - line.start.v) * frac,
  };
  return out === 0 ? p : { u: p.u + line.normal.u * out, v: p.v + line.normal.v * out };
}

/** 线的第 s 米处标高（线性插值）。 */
export function lineYAt(line: RoofLine, s: number): number {
  const frac = line.length <= EPS ? 0 : Math.min(1, Math.max(0, s / line.length));
  return line.yStart + (line.yEnd - line.yStart) * frac;
}

/** 线的朝向角（角点用显式外法向朝向；其余按起止方向）。 */
export function lineYaw(line: RoofLine): number {
  if (line.yaw !== undefined) return line.yaw;
  const dir = sub(line.end, line.start);
  return norm(dir) <= EPS ? 0 : yawOfDirection(dir);
}

/** 线 → 落位坐标系（沿 s、向外 out、标高 y、可选俯仰）。 */
export function lineFrame(line: RoofLine, s: number, out: number, y: number, pitch?: number): PlacementFrame {
  const p = linePoint(line, s, out);
  const yaw = lineYaw(line);
  return pitch === undefined ? { u: p.u, v: p.v, y, yaw } : { u: p.u, v: p.v, y, yaw, pitch };
}

/** 从坡面拓扑导出线族：檐线 → 正脊 → 戗脊 / 山边 → 檐角。 */
export function deriveRoofLines(planes: readonly RoofPlane[], idPrefix = 'roof'): RoofLine[] {
  const lines: RoofLine[] = [];
  const eaveLines: RoofLine[] = [];
  const ridgeSeen = new Set<string>();
  const sideMap = new Map<string, SideEdgeRec>();

  for (const plane of planes) {
    const seg = plane.segment;
    const interior = midpoint(midpoint(plane.eaveStart, plane.eaveEnd), midpoint(plane.ridgeStart, plane.ridgeEnd));

    // 1. 檐线：只取最底段（非举折坡面整条导一次）。
    if (seg === undefined || seg === 0) {
      const normal = outwardNormal(plane.eaveStart, plane.eaveEnd, interior);
      const eave: RoofLine = {
        id: `${idPrefix}.eave.${eaveLines.length}`,
        kind: 'eave',
        planeId: plane.id,
        start: plane.eaveStart,
        end: plane.eaveEnd,
        length: Math.hypot(plane.eaveEnd.u - plane.eaveStart.u, plane.eaveEnd.v - plane.eaveStart.v),
        yStart: plane.eaveY,
        yEnd: plane.eaveY,
        normal,
      };
      eaveLines.push(eave);
      lines.push(eave);
    }

    // 2. 正脊：只取顶段，按边去重（前后坡共享同一条脊线）。
    const isTop = plane.tRange === undefined || plane.tRange[1] >= 1 - 1e-6;
    const ridgeLen = Math.hypot(plane.ridgeEnd.u - plane.ridgeStart.u, plane.ridgeEnd.v - plane.ridgeStart.v);
    if (isTop && ridgeLen > EPS) {
      const key = edgeKey(plane.ridgeStart, plane.ridgeEnd);
      if (!ridgeSeen.has(key)) {
        ridgeSeen.add(key);
        const normal = outwardNormal(plane.eaveStart, plane.eaveEnd, interior);
        lines.push({
          id: `${idPrefix}.ridge.${ridgeSeen.size - 1}`,
          kind: 'ridge',
          planeId: plane.id,
          start: plane.ridgeStart,
          end: plane.ridgeEnd,
          length: ridgeLen,
          yStart: plane.ridgeY,
          yEnd: plane.ridgeY,
          normal,
        });
      }
    }

    // 3. 侧边：eaveStart→ridgeStart、eaveEnd→ridgeEnd（按共享次数归 hip / gable-edge）。
    const sides: readonly [Vec2, Vec2, number, number][] = [
      [plane.eaveStart, plane.ridgeStart, plane.eaveY, plane.ridgeY],
      [plane.eaveEnd, plane.ridgeEnd, plane.eaveY, plane.ridgeY],
    ];
    for (const [ePt, rPt, eY, rY] of sides) {
      const len = Math.hypot(rPt.u - ePt.u, rPt.v - ePt.v);
      if (len <= EPS) continue;
      const key = edgeKey(ePt, rPt);
      const rec = sideMap.get(key);
      if (rec) {
        rec.count += 1;
      } else {
        sideMap.set(key, { a: ePt, b: rPt, ya: eY, yb: rY, plane, count: 1 });
      }
    }
  }

  // 侧边落线：共享 ≥2 面 = 斜脊；独占 = 山边（破风）。
  let hipIdx = 0;
  let gableIdx = 0;
  for (const rec of sideMap.values()) {
    const p = rec.plane;
    const interior = midpoint(midpoint(p.eaveStart, p.eaveEnd), midpoint(p.ridgeStart, p.ridgeEnd));
    const length = Math.hypot(rec.b.u - rec.a.u, rec.b.v - rec.a.v);
    const rise = rec.yb - rec.ya;
    const pitch = Math.atan2(rise, Math.max(EPS, length));
    const isHip = rec.count >= 2;
    lines.push({
      id: isHip ? `${idPrefix}.hip.${hipIdx++}` : `${idPrefix}.gable.${gableIdx++}`,
      kind: isHip ? 'hip' : 'gable-edge',
      planeId: p.id,
      start: rec.a,
      end: rec.b,
      length,
      yStart: rec.ya,
      yEnd: rec.yb,
      normal: outwardNormal(rec.a, rec.b, interior),
      pitch,
    });
  }

  // 4. 檐角：汇总檐线端点；两条檐线交点按外法向叉积定手性，单檐端按起止手性补齐。
  const cornerMap = new Map<string, { point: Vec2; y: number; normals: Vec2[]; handSingle?: 'L' | 'R' }>();
  for (const line of eaveLines) {
    const ends: readonly [Vec2, 'L' | 'R'][] = [
      [line.start, 'R'],
      [line.end, 'L'],
    ];
    for (const [pt, endHand] of ends) {
      const key = pointKey(pt);
      const rec = cornerMap.get(key) ?? { point: pt, y: line.yStart, normals: [], handSingle: endHand };
      rec.normals.push(line.normal);
      rec.handSingle = endHand;
      cornerMap.set(key, rec);
    }
  }
  let cornerIdx = 0;
  for (const rec of cornerMap.values()) {
    let hand: 'L' | 'R';
    if (rec.normals.length >= 2) {
      const n1 = rec.normals[0]!;
      const n2 = rec.normals[1]!;
      const cross = n1.u * n2.v - n1.v * n2.u;
      hand = cross > 0 ? 'L' : 'R';
    } else {
      hand = rec.handSingle ?? 'R';
    }
    const normal = normalized(rec.normals.reduce((acc, n) => add(acc, n), { u: 0, v: 0 }));
    lines.push({
      id: `${idPrefix}.corner.${cornerIdx++}`,
      kind: 'corner',
      start: rec.point,
      end: rec.point,
      length: 0,
      yStart: rec.y,
      yEnd: rec.y,
      normal,
      hand,
      yaw: yawOfDirection(normal),
    });
  }

  return lines;
}
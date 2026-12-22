/**
 * 通用算子 `ops.cut`（B1-2）：平面切（Blender Bisect + Fill）。
 *
 * 语义：
 *   - `plane.point / plane.normal` 定义切平面，符号距离 d = (p − point)·n̂；
 *   - `keep`：`"positive"`（缺省）= 只留 d ≥ 0 一侧；`"negative"` = 只留 d ≤ 0；`"both"` = 两侧都留（各自封口后同件输出）；
 *   - `cap`（缺省 true）：把截交线闭环三角化封口（水密）；闭环不成立 → `ops/cut-cap` 显式报错，不静默漏盖。
 *
 * 输出：新索引网格（position + uv，法线走 `ops.normals` 口径 `autoSmooth 30° / weighted` 重算，
 * 平面附近保持硬棱、曲面保持平滑）；其余逐顶点属性不保留（B1 范围）。
 */

import * as THREE from "three";
import { CUT_DEFAULT_CAP, CUT_DEFAULT_KEEP } from "scene-framework";
import { SceneBakeError } from "../../errors.js";
import { applyNormals } from "./normals.js";

export type CutKeep = "positive" | "negative" | "both";

export interface CutPlane {
  readonly point: readonly number[];
  readonly normal: readonly number[];
}

export interface CutOpOptions {
  readonly plane: CutPlane;
  readonly keep?: CutKeep;
  readonly cap?: boolean;
}

export interface CutStats {
  readonly keep: CutKeep;
  readonly cap: boolean;
  readonly plane: { readonly point: [number, number, number]; readonly normal: [number, number, number] };
  readonly inTriangles: number;
  readonly outTriangles: number;
  readonly capTriangles: number;
  readonly loops: number;
}

interface ClipVert {
  p: [number, number, number];
  uv: [number, number];
  d: number;
}

const fail: (code: string, message: string, detail?: unknown) => never = (code, message, detail) => {
  throw new SceneBakeError(code, message, detail);
};

interface Soup {
  positions: Float64Array;
  uvs: Float64Array | null;
  indices: number[] | null;
  triangleCount: number;
}

function readSoup(geometry: THREE.BufferGeometry): Soup {
  const pos = geometry.getAttribute("position") as THREE.BufferAttribute | undefined;
  if (!pos) fail("ops/param-invalid", "ops.cut 需要 position 属性");
  const uv = geometry.getAttribute("uv") as THREE.BufferAttribute | undefined;
  const positions = new Float64Array(pos.count * 3);
  const uvs = uv ? new Float64Array(pos.count * 2) : null;
  for (let i = 0; i < pos.count; i += 1) {
    positions[i * 3] = pos.getX(i);
    positions[i * 3 + 1] = pos.getY(i);
    positions[i * 3 + 2] = pos.getZ(i);
    if (uvs && uv) {
      uvs[i * 2] = uv.getX(i);
      uvs[i * 2 + 1] = uv.getY(i);
    }
  }
  const index = geometry.getIndex();
  const indices = index ? Array.from(index.array as ArrayLike<number>) : null;
  const triangleCount = index ? Math.floor(index.count / 3) : Math.floor(pos.count / 3);
  return { positions, uvs, indices, triangleCount };
}

function vertexOf(soup: Soup, i: number): [number, number, number] {
  return [soup.positions[i * 3]!, soup.positions[i * 3 + 1]!, soup.positions[i * 3 + 2]!];
}

function uvOf(soup: Soup, i: number): [number, number] {
  return soup.uvs ? [soup.uvs[i * 2]!, soup.uvs[i * 2 + 1]!] : [0, 0];
}

/** 量化键（位置 1e-6 米）：截交线端点配对用。 */
const vkey = (p: readonly [number, number, number]): string =>
  `${Math.round(p[0] * 1e6)},${Math.round(p[1] * 1e6)},${Math.round(p[2] * 1e6)}`;

interface TriOut {
  a: [number, number, number];
  b: [number, number, number];
  c: [number, number, number];
  ua: [number, number];
  ub: [number, number];
  uc: [number, number];
}

function polyArea3(a: readonly [number, number, number], b: readonly [number, number, number], c: readonly [number, number, number]): number {
  const ux = b[0] - a[0], uy = b[1] - a[1], uz = b[2] - a[2];
  const vx = c[0] - a[0], vy = c[1] - a[1], vz = c[2] - a[2];
  const cx = uy * vz - uz * vy;
  const cy = uz * vx - ux * vz;
  const cz = ux * vy - uy * vx;
  return Math.hypot(cx, cy, cz) * 0.5;
}

interface SideResult {
  tris: TriOut[];
  loops: [number, number, number][][];
  cutTriangles: number;
}

/** 切一侧（sign=+1 留 d≥0；sign=-1 留 d≤0），顺带收集截交线段并成环。 */
function clipSide(soup: Soup, origin: [number, number, number], normal: [number, number, number], sign: 1 | -1, eps: number, doCap: boolean): SideResult {
  const tris: TriOut[] = [];
  let cutTriangles = 0;
  const segments: [{ p: [number, number, number]; uv: [number, number] }, { p: [number, number, number]; uv: [number, number] }][] = [];
  for (let t = 0; t < soup.triangleCount; t += 1) {
    const i0 = soup.indices ? soup.indices[t * 3]! : t * 3;
    const i1 = soup.indices ? soup.indices[t * 3 + 1]! : t * 3 + 1;
    const i2 = soup.indices ? soup.indices[t * 3 + 2]! : t * 3 + 2;
    const ids = [i0, i1, i2];
    const poly: ClipVert[] = [];
    for (const id of ids) {
      const p = vertexOf(soup, id);
      const uv = uvOf(soup, id);
      const d = sign * ((p[0] - origin[0]) * normal[0] + (p[1] - origin[1]) * normal[1] + (p[2] - origin[2]) * normal[2]);
      poly.push({ p, uv, d });
    }
    const inside = (d: number): boolean => d >= -eps;
    const insideCount = poly.filter((v) => inside(v.d)).length;
    if (insideCount === 3) {
      tris.push({ a: poly[0]!.p, b: poly[1]!.p, c: poly[2]!.p, ua: poly[0]!.uv, ub: poly[1]!.uv, uc: poly[2]!.uv });
      continue;
    }
    if (insideCount === 0) continue;
    cutTriangles += 1;
    const clipped: ClipVert[] = [];
    const onPlane: { p: [number, number, number]; uv: [number, number] }[] = [];
    for (let k = 0; k < 3; k += 1) {
      const cur = poly[k]!;
      const next = poly[(k + 1) % 3]!;
      const curIn = inside(cur.d);
      const nextIn = inside(next.d);
      if (curIn) clipped.push(cur);
      if (curIn !== nextIn) {
        const denom = cur.d - next.d;
        const alpha = Math.abs(denom) > 1e-18 ? cur.d / denom : 0;
        const ip: [number, number, number] = [
          cur.p[0] + (next.p[0] - cur.p[0]) * alpha,
          cur.p[1] + (next.p[1] - cur.p[1]) * alpha,
          cur.p[2] + (next.p[2] - cur.p[2]) * alpha,
        ];
        const iuv: [number, number] = [cur.uv[0] + (next.uv[0] - cur.uv[0]) * alpha, cur.uv[1] + (next.uv[1] - cur.uv[1]) * alpha];
        const iv: ClipVert = { p: ip, uv: iuv, d: 0 };
        clipped.push(iv);
        onPlane.push({ p: ip, uv: iuv });
      }
    }
    // 落在平面上的原始顶点也算截交点。
    for (const v of poly) if (Math.abs(v.d) <= eps) onPlane.push({ p: v.p, uv: v.uv });
    if (clipped.length >= 3) {
      for (let k = 1; k + 1 < clipped.length; k += 1) {
        const a = clipped[0]!;
        const b = clipped[k]!;
        const c = clipped[k + 1]!;
        if (polyArea3(a.p, b.p, c.p) > 1e-14) {
          tris.push({ a: a.p, b: b.p, c: c.p, ua: a.uv, ub: b.uv, uc: c.uv });
        }
      }
    }
    // 去重（量化键）后应恰有 2 个截交点。
    const uniq = new Map<string, { p: [number, number, number]; uv: [number, number] }>();
    for (const v of onPlane) uniq.set(vkey(v.p), v);
    if (uniq.size === 2) {
      const arr = [...uniq.entries()].sort((x, y) => (x[0] < y[0] ? -1 : x[0] > y[0] ? 1 : 0));
      segments.push([arr[0]![1], arr[1]![1]]);
    }
  }

  const loops = doCap && segments.length > 0 ? closeLoops(segments) : [];
  return { tris, loops, cutTriangles };
}

/** 截交线段 → 闭环（每端点度恰为 2；否则 `ops/cut-cap`）。 */
function closeLoops(
  segments: { p: [number, number, number]; uv: [number, number] }[][],
): [number, number, number][][] {
  const keyOf = new Map<string, [number, number, number]>();
  const adj = new Map<string, string[]>();
  for (const [s0, s1] of segments as { p: [number, number, number]; uv: [number, number] }[][]) {
    const k0 = vkey(s0.p);
    const k1 = vkey(s1.p);
    if (k0 === k1) continue;
    keyOf.set(k0, s0.p);
    keyOf.set(k1, s1.p);
    if (!adj.has(k0)) adj.set(k0, []);
    if (!adj.has(k1)) adj.set(k1, []);
    adj.get(k0)!.push(k1);
    adj.get(k1)!.push(k0);
  }
  const loops: [number, number, number][][] = [];
  const used = new Set<string>();
  const keys = [...adj.keys()].sort();
  for (const start of keys) {
    if (used.has(start)) continue;
    const chain: string[] = [start];
    used.add(start);
    let prev = start;
    let cur = adj.get(start)![0]!;
    let guard = 0;
    while (cur !== start && guard < adj.size + 2) {
      guard += 1;
      chain.push(cur);
      used.add(cur);
      const nexts = adj.get(cur)!;
      const next = nexts.length >= 1 ? nexts.find((k) => k !== prev) ?? nexts[0]! : undefined;
      if (next === undefined) break;
      prev = cur;
      cur = next;
    }
    if (cur !== start) {
      fail("ops/cut-cap", "ops.cut 截交线无法闭合成环（开口边 / 非流形截交），无法封口", { at: keyOf.get(start) });
    }
    // 度数校验：环上每个点应恰有 2 条截交边。
    for (const k of chain) {
      if (adj.get(k)!.length !== 2) {
        fail("ops/cut-cap", "ops.cut 截交线在顶点处分叉（度≠2），无法封口", { at: keyOf.get(k) });
      }
    }
    loops.push(chain.map((k) => keyOf.get(k)!));
  }
  return loops;
}

/** 平面内 2D 基：(u, v) 右手系，v = capNormal × u。 */
function planeBasis(capNormal: [number, number, number]): { u: [number, number, number]; v: [number, number, number] } {
  const ax = Math.abs(capNormal[0]);
  const ay = Math.abs(capNormal[1]);
  const az = Math.abs(capNormal[2]);
  const helper: [number, number, number] = ax <= ay && ax <= az ? [1, 0, 0] : ay <= az ? [0, 1, 0] : [0, 0, 1];
  const cx = helper[1] * capNormal[2] - helper[2] * capNormal[1];
  const cy = helper[2] * capNormal[0] - helper[0] * capNormal[2];
  const cz = helper[0] * capNormal[1] - helper[1] * capNormal[0];
  const len = Math.hypot(cx, cy, cz);
  const u: [number, number, number] = [cx / len, cy / len, cz / len];
  const v: [number, number, number] = [
    capNormal[1] * u[2] - capNormal[2] * u[1],
    capNormal[2] * u[0] - capNormal[0] * u[2],
    capNormal[0] * u[1] - capNormal[1] * u[0],
  ];
  return { u, v };
}

function cross2(ax: number, ay: number, bx: number, by: number): number {
  return ax * by - ay * bx;
}

/** 简单多边形耳切三角化（输入为环顶点序号，输出三角序号三元组；绕向先按 2D 鞋带定成 CCW）。 */
function earClip(points: [number, number][]): [number, number, number][] {
  const n = points.length;
  const order: number[] = [];
  let area2 = 0;
  for (let i = 0; i < n; i += 1) {
    const a = points[i]!;
    const b = points[(i + 1) % n]!;
    area2 += a[0] * b[1] - b[0] * a[1];
  }
  for (let i = 0; i < n; i += 1) order.push(area2 >= 0 ? i : n - 1 - i);
  const tris: [number, number, number][] = [];
  const insideTri = (p: [number, number], a: [number, number], b: [number, number], c: [number, number]): boolean => {
    const d1 = cross2(b[0] - a[0], b[1] - a[1], p[0] - a[0], p[1] - a[1]);
    const d2 = cross2(c[0] - b[0], c[1] - b[1], p[0] - b[0], p[1] - b[1]);
    const d3 = cross2(a[0] - c[0], a[1] - c[1], p[0] - c[0], p[1] - c[1]);
    return d1 >= -1e-12 && d2 >= -1e-12 && d3 >= -1e-12;
  };
  let guard = 0;
  while (order.length > 3 && guard < n * n + 10) {
    guard += 1;
    let clipped = false;
    for (let i = 0; i < order.length; i += 1) {
      const i0 = order[(i + order.length - 1) % order.length]!;
      const i1 = order[i]!;
      const i2 = order[(i + 1) % order.length]!;
      const a = points[i0]!;
      const b = points[i1]!;
      const c = points[i2]!;
      if (cross2(b[0] - a[0], b[1] - a[1], c[0] - b[0], c[1] - b[1]) <= 1e-14) continue; // 凹角 / 退化
      let hole = false;
      for (const j of order) {
        if (j === i0 || j === i1 || j === i2) continue;
        if (insideTri(points[j]!, a, b, c)) {
          hole = true;
          break;
        }
      }
      if (hole) continue;
      tris.push([i0, i1, i2]);
      order.splice(i, 1);
      clipped = true;
      break;
    }
    if (!clipped) break;
  }
  if (order.length === 3) tris.push([order[0]!, order[1]!, order[2]!]);
  return tris;
}

function capTriangles(loops: [number, number, number][][], capNormal: [number, number, number]): TriOut[] {
  const out: TriOut[] = [];
  const { u, v } = planeBasis(capNormal);
  for (const loop of loops) {
    if (loop.length < 3) continue;
    const pts2: [number, number][] = loop.map((p) => [p[0] * u[0] + p[1] * u[1] + p[2] * u[2], p[0] * v[0] + p[1] * v[1] + p[2] * v[2]]);
    for (const [i0, i1, i2] of earClip(pts2)) {
      const a = loop[i0]!;
      const b = loop[i1]!;
      const c = loop[i2]!;
      // 校验绕向：三角法线须与 capNormal 同向，反向则交换。
      const nx = (b[1] - a[1]) * (c[2] - a[2]) - (b[2] - a[2]) * (c[1] - a[1]);
      const ny = (b[2] - a[2]) * (c[0] - a[0]) - (b[0] - a[0]) * (c[2] - a[2]);
      const nz = (b[0] - a[0]) * (c[1] - a[1]) - (b[1] - a[1]) * (c[0] - a[0]);
      const dot = nx * capNormal[0] + ny * capNormal[1] + nz * capNormal[2];
      const uvOfP = (p: [number, number, number]): [number, number] => [
        p[0] * u[0] + p[1] * u[1] + p[2] * u[2],
        p[0] * v[0] + p[1] * v[1] + p[2] * v[2],
      ];
      if (dot >= 0) out.push({ a, b, c, ua: uvOfP(a), ub: uvOfP(b), uc: uvOfP(c) });
      else out.push({ a, b: c, c: b, ua: uvOfP(a), ub: uvOfP(c), uc: uvOfP(b) });
    }
  }
  return out;
}

/** 施加 `ops.cut`：平面裁剪 +（cap）封口，输出带 uv 的索引网格并按 normals 口径重算法线。 */
export function applyCut(geometry: THREE.BufferGeometry, options: CutOpOptions): THREE.BufferGeometry {
  const plane = options?.plane;
  if (!plane || typeof plane !== "object") fail("ops/param-invalid", "ops.cut 需要 plane { point, normal }");
  const pt = plane.point;
  const nr = plane.normal;
  if (!Array.isArray(pt) || pt.length !== 3 || pt.some((n) => typeof n !== "number" || !Number.isFinite(n))) {
    fail("ops/param-invalid", "ops.cut.plane.point 必须是长度 3 的有限数数组", { point: pt });
  }
  if (!Array.isArray(nr) || nr.length !== 3 || nr.some((n) => typeof n !== "number" || !Number.isFinite(n))) {
    fail("ops/param-invalid", "ops.cut.plane.normal 必须是长度 3 的有限数数组", { normal: nr });
  }
  const nlen = Math.hypot(nr[0] as number, nr[1] as number, nr[2] as number);
  if (!(nlen > 1e-12)) fail("ops/param-invalid", "ops.cut.plane.normal 不能为零向量", { normal: nr });
  const origin: [number, number, number] = [pt[0] as number, pt[1] as number, pt[2] as number];
  const normal: [number, number, number] = [(nr[0] as number) / nlen, (nr[1] as number) / nlen, (nr[2] as number) / nlen];
  const keep: CutKeep = options.keep ?? CUT_DEFAULT_KEEP;
  if (keep !== "positive" && keep !== "negative" && keep !== "both") {
    fail("ops/param-invalid", 'ops.cut.keep 必须是 "positive" | "negative" | "both"', { keep });
  }
  const doCap = options.cap ?? CUT_DEFAULT_CAP;
  if (typeof doCap !== "boolean") fail("ops/param-invalid", "ops.cut.cap 必须是布尔", { cap: doCap });

  const soup = readSoup(geometry);
  const eps = 1e-6;

  const sides: { sign: 1 | -1; capNormal: [number, number, number] }[] = [];
  if (keep === "positive" || keep === "both") sides.push({ sign: 1, capNormal: [-normal[0], -normal[1], -normal[2]] });
  if (keep === "negative" || keep === "both") sides.push({ sign: -1, capNormal: [normal[0], normal[1], normal[2]] });

  const tris: TriOut[] = [];
  /** 与 tris 等长：该三角是否属于新切出来的封口 cap 面（cap∩侧壁的边要标硬边）。 */
  const triIsCap: boolean[] = [];
  let capTriCount = 0;
  let loopCount = 0;
  for (const side of sides) {
    const result = clipSide(soup, origin, normal, side.sign, eps, doCap);
    tris.push(...result.tris);
    for (let k = 0; k < result.tris.length; k += 1) triIsCap.push(false);
    loopCount += result.loops.length;
    if (doCap && result.loops.length > 0) {
      const caps = capTriangles(result.loops, side.capNormal);
      capTriCount += caps.length;
      tris.push(...caps);
      for (let k = 0; k < caps.length; k += 1) triIsCap.push(true);
    }
  }

  // 焊接（position 1e-6 + uv 1e-6 量化键）→ 索引网格。
  const positions: number[] = [];
  const uvs: number[] = [];
  const indices: number[] = [];
  const intern = new Map<string, number>();
  const pushVert = (p: [number, number, number], uv: [number, number]): number => {
    const key = `${Math.round(p[0] * 1e6)},${Math.round(p[1] * 1e6)},${Math.round(p[2] * 1e6)}|${Math.round(uv[0] * 1e6)},${Math.round(uv[1] * 1e6)}`;
    const existing = intern.get(key);
    if (existing !== undefined) return existing;
    const id = positions.length / 3;
    positions.push(p[0], p[1], p[2]);
    uvs.push(uv[0], uv[1]);
    intern.set(key, id);
    return id;
  };
  const capEdgeSet = new Set<string>();
  const sideEdgeSet = new Set<string>();
  const triCount = tris.length;
  for (let t = 0; t < triCount; t += 1) {
    const tri = tris[t]!;
    const ia = pushVert(tri.a, tri.ua);
    const ib = pushVert(tri.b, tri.ub);
    const ic = pushVert(tri.c, tri.uc);
    if (ia === ib || ib === ic || ia === ic) continue;
    indices.push(ia, ib, ic);
    const target = triIsCap[t] ? capEdgeSet : sideEdgeSet;
    for (const [u, v] of [[ia, ib], [ib, ic], [ic, ia]] as const) {
      target.add(u < v ? `${u}|${v}` : `${v}|${u}`);
    }
  }
  // 新切 cap 与侧壁的分界线：既是 cap 三角的边、也是侧壁三角的边 → 声明为 sharp（法线不共扇）。
  const sharpPairs: [number, number][] = [];
  for (const key of capEdgeSet) {
    if (!sideEdgeSet.has(key)) continue;
    const [a, b] = key.split("|");
    sharpPairs.push([Number(a), Number(b)]);
  }
  const raw = new THREE.BufferGeometry();
  raw.setAttribute("position", new THREE.BufferAttribute(new Float32Array(positions), 3));
  raw.setAttribute("uv", new THREE.BufferAttribute(new Float32Array(uvs), 2));
  raw.setIndex(new THREE.BufferAttribute(positions.length / 3 > 65535 ? new Uint32Array(indices) : new Uint16Array(indices), 1));
  if (sharpPairs.length > 0) raw.userData = { surfaceMesh: { sharp: sharpPairs } };
  raw.computeVertexNormals();

  const out = indices.length > 0 ? applyNormals(raw, { autoSmooth: 30, weighted: true }) : raw;
  out.computeBoundingBox();
  out.computeBoundingSphere();
  const stats: CutStats = {
    keep,
    cap: doCap,
    plane: { point: origin, normal },
    inTriangles: soup.triangleCount,
    outTriangles: indices.length / 3,
    capTriangles: capTriCount,
    loops: loopCount,
  };
  out.userData = { ...out.userData, cutStats: stats };
  return out;
}
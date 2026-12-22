/**
 * 挤出（extrude）几何 —— three 适配器层。
 *
 * 两个口径，同一入口：
 *   - 无 `path`：老口径 v1 —— 2D 外环（XY 平面）沿 +Z 拉伸 depth，前后盖面 + 侧壁，耳切盖面。
 *     输出字节级保持（P0 前老行不改）。
 *   - 有 `path`（P1-1 profileSweep）：任意 2D 截面（外环 + 可带孔 `holes`）沿 `path` 逐站扫掠：
 *     RMF 标架（双反射，首站法向偏好 X / Y 以复现「u→X、v→Y 沿 +Z」的老方位），逐站 `scale`（缩放）
 *     与 `twist`（绕切向转，度），带孔盖面（桥接 + 耳切），逐条带平面法线。
 *
 * 三角口径（与 Frame `archetypeRuntime.triOf`、`rowSchema.ts` 的 EXTRUDE_EXTRA 头注同式）：
 *   R = 外环点数 + Σ 孔环点数；H = 孔环数；S = path 站数；total = 2(S−1)R + 2(R + 2H − 2)。
 * 约束：`bevel` 仍不支持（两口径都显式拒绝，不静默退化）。
 */

import * as THREE from "three";
import type { BuilderParams } from "scene-framework";
import type { ContourPoint } from "scene-framework";
import { parseContourPoints, pointInRing, ringArea, validateContour } from "scene-framework";
import { SceneBakeError } from "../../errors.js";
import { readNumberSoft } from "../params/validate.js";
import { readAngleTable, rotationMinimizingFrames } from "../topology/frames.js";
import { sampleCurve } from "../formula/curve.js";
import { declareSurfaceFaces } from "../topology/surfaceMesh.js";

/**
 * 简单多边形三角化（耳切法）。
 *
 * 扇形三角只对凸轮廓成立：凹轮廓（驾驶室前脸、挡泥板、船艏）用扇形会漏盖，
 * 缺口处的洞还会让盖面法线算错。耳切对任意简单多边形成立，代价是 O(n²)，
 * 轮廓点数几十量级可以忽略。
 *
 * `tolerateDuplicates`：桥接孔环后的合并环里，桥两端顶点是重复坐标（同为桥交点）。
 * 老口径 blocking 用「非严格包含」（边界上的点也算挡住）；带孔口径只把「与三角形顶点同坐标」
 * 的重复点视为不挡，其余点仍是非严格包含（+ eps 容差）—— 耳朵边上的点必须挡。
 * 默认关 = 老行为。
 */
function earClipRing(points: readonly ContourPoint[], tolerateDuplicates = false): number[] {
  const n = points.length;
  if (n < 3) return [];
  const xs = points.map((p) => p[0]);
  const ys = points.map((p) => p[1]);
  // 统一成逆时针（耳切要求顶点按 CCW 排列；轮廓写反了会把耳朵切到外面去）。
  let area = 0;
  for (let i = 0; i < n; i++) {
    const j = (i + 1) % n;
    area += xs[i]! * ys[j]! - xs[j]! * ys[i]!;
  }
  let order = area >= 0 ? [...Array(n).keys()] : [...Array(n).keys()].reverse();
  // 容差按轮廓尺度归一：阶梯剖面等轮廓上常有「设计上共线」的顶点（各级踏步外角都在同一条斜线上），
  // 浮点噪声下三点叉积是 1e-17 量级而非严格 0，精确判零会把它当合法耳朵切出零面积三角，
  // 量化进 GLB 后就是退化三角（geom-degenerate 门禁直接拦）。先剔除共线冗余顶点再耳切。
  let scale = 1e-6;
  for (const p of points) scale = Math.max(scale, Math.abs(p[0]), Math.abs(p[1]));
  const eps = scale * scale * 1e-9;

  const pointAt = (index: number): ContourPoint => points[index]!;
  const crossAt = (a: number, b: number, c: number): number => {
    const pa = pointAt(a);
    const pb = pointAt(b);
    const pc = pointAt(c);
    return (pb[0] - pa[0]) * (pc[1] - pa[1]) - (pb[1] - pa[1]) * (pc[0] - pa[0]);
  };
  const isDuplicate = (p: ContourPoint, q: ContourPoint): boolean =>
    Math.abs(p[0] - q[0]) <= eps && Math.abs(p[1] - q[1]) <= eps;
  // 两种口径：
  // - 老口径（tolerateDuplicates=false）：非严格包含、不算容差 —— 与 P0 前逐位一致。
  // - 带孔口径（true）：① 跳过与三角形顶点同坐标的「重复点」（桥接对偶点）；② 其余点用
  //   「非严格包含 + eps 容差」——落在耳朵边 / 对角线上的点必须挡住，否则凹轮廓（工字钢、
  //   带肋型材）会切出跨过顶点对角线的耳朵，剩下的多边形退化成共线残条而停摆。
  const inside = (p: ContourPoint, a: ContourPoint, b: ContourPoint, c: ContourPoint): boolean => {
    if (tolerateDuplicates && (isDuplicate(p, a) || isDuplicate(p, b) || isDuplicate(p, c))) return false;
    const d1 = (p[0] - b[0]) * (a[1] - b[1]) - (a[0] - b[0]) * (p[1] - b[1]);
    const d2 = (p[0] - c[0]) * (b[1] - c[1]) - (b[0] - c[0]) * (p[1] - c[1]);
    const d3 = (p[0] - a[0]) * (c[1] - a[1]) - (c[0] - a[0]) * (p[1] - a[1]);
    const tol = tolerateDuplicates ? eps : 0;
    const hasNeg = d1 < -tol || d2 < -tol || d3 < -tol;
    const hasPos = d1 > tol || d2 > tol || d3 > tol;
    return !(hasNeg && hasPos);
  };

  let pruned = true;
  while (pruned && order.length > 3) {
    pruned = false;
    for (let i = 0; i < order.length; i++) {
      const ia = order[(i + order.length - 1) % order.length]!;
      const ib = order[i]!;
      const ic = order[(i + 1) % order.length]!;
      if (Math.abs(crossAt(ia, ib, ic)) <= eps) {
        order.splice(i, 1);
        pruned = true;
        break;
      }
    }
  }

  const list = [...order];
  const out: number[] = [];
  let guard = 0;
  while (list.length > 3 && guard++ < n * n) {
    let clipped = false;
    for (let i = 0; i < list.length; i++) {
      const ia = list[(i + list.length - 1) % list.length]!;
      const ib = list[i]!;
      const ic = list[(i + 1) % list.length]!;
      if (crossAt(ia, ib, ic) <= eps) continue; // 凹角或共线点不能当耳朵
      let blocked = false;
      for (const other of list) {
        if (other === ia || other === ib || other === ic) continue;
        if (inside(pointAt(other), pointAt(ia), pointAt(ib), pointAt(ic))) { blocked = true; break; }
      }
      if (blocked) continue;
      out.push(ia, ib, ic);
      list.splice(i, 1);
      clipped = true;
      break;
    }
    if (!clipped) break; // 自交轮廓：剩下的交给上层校验，不硬凑三角
  }
  if (list.length === 3 && crossAt(list[0]!, list[1]!, list[2]!) > eps) out.push(list[0]!, list[1]!, list[2]!);
  return out;
}

/**
 * 轮廓挤出。参数：
 * - `outline`: [[x,y],...] 外环点列（局部 XY 平面，顺逆时针都行）
 * - `depth`: 挤出厚度（沿 +Z，米）；带 `path` 时槽位保留但不参与几何
 * - `bevel`: 端部倒角半径（0 = 直切；v1 先做直切，倒角预留参数位）
 * - `path`: [[x,y,z],...] 扫掠路径站点（局部坐标，≥2 站）；不给 = 老口径沿 +Z 拉伸
 * - `scale`: [[t, s],...] 沿归一化弧长 t∈[0,1] 的截面缩放表（分段线性，两端外推取端值；缺省 1）
 * - `twist`: [[t, 度],...] 沿归一化弧长绕切向的扭转表（单位度；缺省 0）
 * - `holes`: [[[x,y],...],...] 孔环点列（与 outline 同平面；仅带 path 时支持）
 */
export function extrudeGeometry(params: BuilderParams): THREE.BufferGeometry {
  const outline = parseContourPoints(params["outline"]);
  if (!outline || outline.length < 3) {
    throw new SceneBakeError("props/param-invalid", "extrude.outline 必须是至少 3 个 [x,y] 的数组", { value: params["outline"] });
  }
  const depth = readNumberSoft(params, "depth", 0.1, 1e-4, 400);
  const bevel = readNumberSoft(params, "bevel", 0, 0, 0.2);
  if (bevel > 1e-9) {
    // 倒角挤出留待第二版；先显式拒绝，避免静默退化成直切。
    throw new SceneBakeError("props/contour-unsupported", "extrude 倒角（bevel）暂未支持", { bevel });
  }
  if (params["path"] !== undefined && params["path"] !== null) {
    return sweepAlongPath(params, outline);
  }
  if (params["holes"] !== undefined && params["holes"] !== null && Array.isArray(params["holes"]) && params["holes"].length > 0) {
    // 孔环只随 profileSweep（带 path）支持：老口径沿 +Z 拉伸的带孔盖面尚未开放，显式拒绝不静默丢孔。
    throw new SceneBakeError("props/contour-unsupported", "extrude.holes 需要同时给 path（profileSweep）", {});
  }

  const contour = { outer: { points: outline }, holes: [] };
  const issues = validateContour(contour);
  const errors = issues.filter((issue) => issue.severity === "error");
  if (errors.length > 0) {
    throw new SceneBakeError("props/contour-invalid", errors[0].message, { issues });
  }
  const n = outline.length;
  const positions: number[] = [];
  const normals: number[] = [];
  const uvs: number[] = [];
  const indices: number[] = [];

  // 前后两层顶点：前层 z=0，后层 z=depth。
  for (const [x, y] of outline) {
    positions.push(x, y, 0);
    normals.push(0, 0, 1);
    uvs.push(x, y);
  }
  for (const [x, y] of outline) {
    positions.push(x, y, depth);
    normals.push(0, 0, -1);
    uvs.push(x, y);
  }

  // 盖面：耳切三角化（凹轮廓也成立），前后盖共用一个三角序列、索引错开一层。
  const capTris = earClipRing(outline);
  if (capTris.length === 0) {
    throw new SceneBakeError("props/contour-invalid", "extrude.outline 无法三角化（自交或退化）", { outline });
  }
  const faces: number[][] = [];
  for (let t = 0; t < capTris.length; t += 3) {
    indices.push(capTris[t]!, capTris[t + 1]!, capTris[t + 2]!); // 前盖（+Z）
    faces.push([capTris[t]!, capTris[t + 1]!, capTris[t + 2]!]);
    indices.push(n + capTris[t + 2]!, n + capTris[t + 1]!, n + capTris[t]!); // 后盖（-Z）
    faces.push([n + capTris[t + 2]!, n + capTris[t + 1]!, n + capTris[t]!]);
  }

  // 侧壁：每边一个四边形，法线沿轮廓边的水平外法向。
  for (let i = 0; i < n; i++) {
    const j = (i + 1) % n;
    const [x1, y1] = outline[i] as ContourPoint;
    const [x2, y2] = outline[j] as ContourPoint;
    const edgeX = x2 - x1;
    const edgeY = y2 - y1;
    const length = Math.hypot(edgeX, edgeY) || 1;
    // 逆时针轮廓的外法向 = (edgeY, -edgeX)/length。
    const nx = edgeY / length;
    const ny = -edgeX / length;

    const base = positions.length / 3;
    positions.push(x1, y1, 0, x2, y2, 0, x2, y2, depth, x1, y1, depth);
    for (let k = 0; k < 4; k++) normals.push(nx, ny, 0);
    uvs.push(0, 0, length, 0, length, depth, 0, depth);
    indices.push(base, base + 1, base + 2, base, base + 2, base + 3);
    faces.push([base, base + 1, base + 2, base + 3]);
  }

  const geometry = new THREE.BufferGeometry();
  geometry.setAttribute("position", new THREE.Float32BufferAttribute(positions, 3));
  geometry.setAttribute("normal", new THREE.Float32BufferAttribute(normals, 3));
  geometry.setAttribute("uv", new THREE.Float32BufferAttribute(uvs, 2));
  geometry.setIndex(indices);
  declareSurfaceFaces(geometry, faces);
  geometry.computeBoundingBox();
  geometry.computeBoundingSphere();
  return geometry;
}

// ── P1-1 profileSweep：任意截面（可带孔）沿路径扫掠 ────────────────────────────

type Vec3 = readonly [number, number, number];

/** 分段线性表 [[t, v], …] → 求值函数（两端外推取端值；缺省常数）。 */
function readTable(value: unknown, name: string, fallback: number, label: string): (t: number) => number {
  if (value === undefined || value === null) return () => fallback;
  if (!Array.isArray(value) || value.length === 0) {
    throw new SceneBakeError("props/param-invalid", `${label}.${name} 必须是 [[t, 数值], …] 表`, { value });
  }
  const pts: [number, number][] = [];
  for (const item of value) {
    if (!Array.isArray(item) || item.length !== 2 || !Number.isFinite(item[0]) || !Number.isFinite(item[1]) || typeof item[0] !== "number" || typeof item[1] !== "number") {
      throw new SceneBakeError("props/param-invalid", `${label}.${name} 表项必须是 [t, 数值]`, { value });
    }
    pts.push([item[0], item[1]]);
  }
  for (let i = 1; i < pts.length; i += 1) {
    if (pts[i]![0] < pts[i - 1]![0]) {
      throw new SceneBakeError("props/param-invalid", `${label}.${name} 的 t 必须非降序`, { value });
    }
  }
  const first = pts[0]!;
  const last = pts[pts.length - 1]!;
  return (t: number): number => {
    if (t <= first[0]) return first[1];
    if (t >= last[0]) return last[1];
    for (let i = 1; i < pts.length; i += 1) {
      const a = pts[i - 1]!;
      const b = pts[i]!;
      if (t <= b[0]) {
        if (b[0] === a[0]) return b[1];
        return a[1] + ((b[1] - a[1]) * (t - a[0])) / (b[0] - a[0]);
      }
    }
    return last[1];
  };
}

/** 路径站点：[[x,y,z], …] 至多 2 站以上，全部有限数字。 */
function readPath(value: unknown, label: string): THREE.Vector3[] {
  if (!Array.isArray(value) || value.length < 2) {
    throw new SceneBakeError("props/param-invalid", `${label}.path 至少需要 2 个 [x,y,z] 站点`, { value });
  }
  const out: THREE.Vector3[] = [];
  for (const item of value) {
    if (!Array.isArray(item) || item.length !== 3) {
      throw new SceneBakeError("props/param-invalid", `${label}.path 站必须是 [x,y,z]`, { value: item });
    }
    const [x, y, z] = item as [unknown, unknown, unknown];
    if (typeof x !== "number" || typeof y !== "number" || typeof z !== "number" || !Number.isFinite(x) || !Number.isFinite(y) || !Number.isFinite(z)) {
      throw new SceneBakeError("props/param-invalid", `${label}.path 站坐标必须有限数字`, { value: item });
    }
    out.push(new THREE.Vector3(x, y, z));
  }
  return out;
}

/** 孔环：[[[x,y],…], …]；非法给 null 由上层报错。 */
function readHoles(value: unknown, label: string): ContourPoint[][] {
  if (value === undefined || value === null) return [];
  if (!Array.isArray(value)) {
    throw new SceneBakeError("props/param-invalid", `${label}.holes 必须是孔环点列表的数组`, { value });
  }
  const rings: ContourPoint[][] = [];
  for (let i = 0; i < value.length; i += 1) {
    const pts = parseContourPoints(value[i]);
    if (!pts) throw new SceneBakeError("props/param-invalid", `${label}.holes[${i}] 必须是 [x,y][]`, { value: value[i] });
    rings.push(pts);
  }
  return rings;
}

/** 去掉连续重复点与首尾重复（桥接 / 耳切要求环上无重合相邻点）。 */
function stripRing(points: readonly ContourPoint[]): ContourPoint[] {
  const out: ContourPoint[] = [];
  for (const p of points) {
    const last = out[out.length - 1];
    if (last && Math.hypot(p[0] - last[0], p[1] - last[1]) < 1e-9) continue;
    out.push(p);
  }
  while (out.length > 1 && Math.hypot(out[0]![0] - out[out.length - 1]![0], out[0]![1] - out[out.length - 1]![1]) < 1e-9) out.pop();
  return out;
}

interface RingRef {
  pt: ContourPoint;
  /** 0 = 外环；k+1 = holes[k] */
  ring: number;
  idx: number;
}

function orient(a: ContourPoint, b: ContourPoint, c: ContourPoint): number {
  return (b[0] - a[0]) * (c[1] - a[1]) - (b[1] - a[1]) * (c[0] - a[0]);
}

/** 两线段是否「真交叉」（端点接触、共线不记）。 */
function segmentsCrossProper(a: ContourPoint, b: ContourPoint, c: ContourPoint, d: ContourPoint, eps: number): boolean {
  const d1 = orient(a, b, c);
  const d2 = orient(a, b, d);
  const d3 = orient(c, d, a);
  const d4 = orient(c, d, b);
  return ((d1 > eps && d2 < -eps) || (d1 < -eps && d2 > eps)) && ((d3 > eps && d4 < -eps) || (d3 < -eps && d4 > eps));
}

/**
 * 带孔多边形 → 单个简单环（标准孔桥接）：每个孔从「x 最大」的顶点向当前合并环上某个可见顶点拉一条桥，
 * 沿孔环（CW）走一圈再经桥返回。孔按 x 最大值降序接入（先接右侧孔，桥不会跨过后接的孔）。
 * 返回合并点列与每点来源（ring/idx），供盖面三角化后回查 3D 站坐标。
 */
function bridgeHoles(outer: readonly ContourPoint[], holes: readonly ContourPoint[][]): RingRef[] {
  let merged: RingRef[] = outer.map((pt, idx) => ({ pt, ring: 0, idx }));
  const order = holes
    .map((ring, k) => ({ ring, k, maxX: Math.max(...ring.map((p) => p[0])) }))
    .sort((a, b) => b.maxX - a.maxX);
  const pending = new Set(order.map((o) => o.k));
  for (const { k, ring } of order) {
    // 孔顶点：x 最大（并列取 y 最小）者作桥头
    let hi = 0;
    for (let i = 1; i < ring.length; i += 1) {
      const p = ring[i]!;
      const q = ring[hi]!;
      if (p[0] > q[0] + 1e-12 || (Math.abs(p[0] - q[0]) <= 1e-12 && p[1] < q[1])) hi = i;
    }
    const M = ring[hi]!;
    const holeEdges: [ContourPoint, ContourPoint][] = ring.map((p, i) => [p, ring[(i + 1) % ring.length]!]);
    const otherHoles: [ContourPoint, ContourPoint][] = [];
    for (const j of pending) {
      if (j === k) continue;
      const r = holes[j]!;
      r.forEach((p, i) => otherHoles.push([p, r[(i + 1) % r.length]!]));
    }
    // 候选：按距离升序的合并环顶点；桥不得与任何环边真交叉，且桥中点须在实体内部（外环内、其余孔外）
    const cands = merged
      .map((ref, p) => ({ p, dist: Math.hypot(ref.pt[0] - M[0], ref.pt[1] - M[1]) }))
      .sort((a, b) => a.dist - b.dist || a.p - b.p);
    let pick = -1;
    for (const { p, dist } of cands) {
      if (dist < 1e-9) continue;
      const P = merged[p]!.pt;
      const mid: ContourPoint = [(M[0] + P[0]) / 2, (M[1] + P[1]) / 2];
      if (!pointInRing(mid, outer)) continue;
      if (pending.size > 1) {
        let inOtherHole = false;
        for (const j of pending) {
          if (j !== k && pointInRing(mid, holes[j]!)) { inOtherHole = true; break; }
        }
        if (inOtherHole) continue;
      }
      const n = merged.length;
      let bad = false;
      for (let e = 0; e < n && !bad; e += 1) {
        if (e === p || (e + 1) % n === p) continue; // 与 P 相接的边
        if (segmentsCrossProper(M, P, merged[e]!.pt, merged[(e + 1) % n]!.pt, 1e-14)) bad = true;
      }
      for (const [a, b] of holeEdges) {
        if (bad) break;
        if ((a === M || b === M)) continue; // 与 M 相接的孔边
        if (segmentsCrossProper(M, P, a, b, 1e-14)) bad = true;
      }
      for (const [a, b] of otherHoles) {
        if (bad) break;
        if (segmentsCrossProper(M, P, a, b, 1e-14)) bad = true;
      }
      if (!bad) { pick = p; break; }
    }
    if (pick < 0) {
      throw new SceneBakeError("props/contour-invalid", `extrude.holes[${k}] 无法与外环桥接（孔越界或与其它环相交）`, { hole: k });
    }
    // 拼接：… merged[pick] → 孔环（CW 走一圈）→ M → merged[pick] → …
    const insert: RingRef[] = [];
    for (let s = 0; s < ring.length; s += 1) {
      const idx = (hi + s) % ring.length;
      insert.push({ pt: ring[idx]!, ring: k + 1, idx });
    }
    insert.push({ pt: ring[hi]!, ring: k + 1, idx: hi });
    insert.push({ pt: merged[pick]!.pt, ring: merged[pick]!.ring, idx: merged[pick]!.idx });
    merged = [...merged.slice(0, pick + 1), ...insert, ...merged.slice(pick + 1)];
    pending.delete(k);
  }
  return merged;
}

interface Station {
  origin: THREE.Vector3;
  tangent: THREE.Vector3;
  normal: THREE.Vector3;
  binormal: THREE.Vector3;
  cos: number;
  sin: number;
  scale: number;
  /** 归一化弧长位置 t∈[0,1]（UV 的 v 坐标也用实际弧长，这里留作调试） */
  t: number;
  arc: number;
}

/**
 * 扫掠内核的声明输入（`extrude` 带 `path` 与通用算子 `ops.sweep` 共用这一份，不抄第二份）：
 *   outline 外环 [[x,y],…]（闭合环，≥3 点）；holes 可选孔环；path 站点 [[x,y,z],…]（≥2 站）；
 *   scale / twist 沿归一化弧长的分段线性表；label 仅用于报错前缀（"extrude" / "ops.sweep"）。
 */
export interface SweepProfileSpec {
  readonly outline: readonly ContourPoint[];
  readonly holes?: unknown;
  readonly path: unknown;
  /** 路径重采样：`"none"`（缺省，历史字节）/ `"smooth"`（向心 CR × `SWEEP_PATH_SMOOTH_FACTOR`）。 */
  readonly pathResample?: unknown;
  readonly scale?: unknown;
  readonly twist?: unknown;
  readonly label?: string;
}

/** `pathResample:"smooth"` 的路径细分倍数：站数 S = (原站点数 − 1) × 4 + 1（契约 `sweepTrianglesOf` 同源）。 */
export const SWEEP_PATH_SMOOTH_FACTOR = 4;

/**
 * 任意 2D 截面（可带孔）沿 3D 路径扫掠（P1-1 profileSweep 内核；P2-0c `ops.sweep` 复用）。
 * 三角口径：R = 外环点数 + Σ 孔环点数；H = 孔环数；S = path 站数；total = 2(S−1)R + 2(R + 2H − 2)。
 */
export function sweepProfileAlongPath(spec: SweepProfileSpec): THREE.BufferGeometry {
  const label = spec.label ?? "extrude";
  const outline = stripRing(spec.outline);
  if (outline.length < 3) {
    throw new SceneBakeError("props/param-invalid", `${label}.outline 去掉重复点后不足 3 点`, {});
  }
  const holesRaw = readHoles(spec.holes, label).map(stripRing);
  const contour = { outer: { points: outline }, holes: holesRaw.map((points) => ({ points })) };
  const errors = validateContour(contour).filter((issue) => issue.severity === "error");
  if (errors.length > 0) {
    throw new SceneBakeError("props/contour-invalid", errors[0]!.message, { issues: validateContour(contour) });
  }
  const rawPath = readPath(spec.path, label);
  const pathResample = spec.pathResample ?? "none";
  if (pathResample !== "none" && pathResample !== "smooth") {
    throw new SceneBakeError("props/param-invalid", `${label}.pathResample 只能是 "none"|"smooth"，实际: ${String(pathResample)}`, {
      value: pathResample,
    });
  }
  const path =
    pathResample === "smooth"
      ? sampleCurve({
          kind: "catmull",
          points: rawPath.map((p) => [p.x, p.y, p.z]),
          samples: (rawPath.length - 1) * SWEEP_PATH_SMOOTH_FACTOR + 1,
          arcLength: false,
          parameter: "centripetal",
        }).map((row) => new THREE.Vector3(row[0]!, row[1]!, row[2]!))
      : rawPath;
  const scaleAt = readTable(spec.scale, "scale", 1, label);
  const twistAt = readAngleTable(spec.twist, "twist", label, 0);

  // 环定向：外环 CCW、孔环 CW → 侧壁同一绕序即各自朝外（孔壁朝孔内 = 实体外侧）。
  const ccw = (ring: ContourPoint[], want: number): ContourPoint[] => {
    const a = ringArea(ring);
    if (a === 0) return ring;
    return Math.sign(a) === want ? ring : [...ring].reverse();
  };
  const rings: ContourPoint[][] = [ccw(outline, 1), ...holesRaw.map((r) => ccw(r, -1))];

  // 弧长参数化
  const arcs: number[] = [0];
  for (let i = 1; i < path.length; i += 1) arcs.push(arcs[i - 1]! + path[i]!.distanceTo(path[i - 1]!));
  const total = arcs[arcs.length - 1]!;
  if (total < 1e-9) {
    throw new SceneBakeError("props/param-invalid", "extrude.path 总长为 0（全部站点重合）", {});
  }

  // 标架：首站法向偏好世界 X（路径近 X 时退世界 Y）→ 沿 +Z 时正好复现 u→X、v→Y 的老 extrude 方位。
  const t0 = path[1]!.clone().sub(path[0]!).normalize();
  const seed = Math.abs(t0.x) < 0.9 ? new THREE.Vector3(1, 0, 0) : new THREE.Vector3(0, 1, 0);
  const frames = rotationMinimizingFrames(path, seed);
  const stations: Station[] = path.map((origin, i) => {
    const t = arcs[i]! / total;
    const deg = twistAt(t);
    const rad = (deg * Math.PI) / 180;
    return {
      origin, tangent: frames[i]!.tangent, normal: frames[i]!.normal, binormal: frames[i]!.binormal,
      cos: Math.cos(rad), sin: Math.sin(rad), scale: scaleAt(t), t, arc: arcs[i]!,
    };
  });
  const stationPoint = (st: Station, u: number, v: number, out: THREE.Vector3): THREE.Vector3 => {
    const ru = (u * st.cos - v * st.sin) * st.scale;
    const rv = (u * st.sin + v * st.cos) * st.scale;
    return out
      .copy(st.origin)
      .addScaledVector(st.normal, ru)
      .addScaledVector(st.binormal, rv);
  };

  const positions: number[] = [];
  const normals: number[] = [];
  const uvs: number[] = [];
  const indices: number[] = [];
  const faces: number[][] = [];
  const pA = new THREE.Vector3();
  const pB = new THREE.Vector3();
  const pC = new THREE.Vector3();
  const pD = new THREE.Vector3();
  const e1 = new THREE.Vector3();
  const e2 = new THREE.Vector3();
  const nrm = new THREE.Vector3();

  // 侧壁：逐环边 × 逐站段，独立四边形（平面法线 = 条带法线）。
  let ringDist = 0;
  for (const ring of rings) {
    for (let j = 0; j < ring.length; j += 1) {
      const a = ring[j]!;
      const b = ring[(j + 1) % ring.length]!;
      const edgeLen = Math.hypot(b[0] - a[0], b[1] - a[1]);
      if (edgeLen < 1e-9) continue;
      for (let i = 0; i < stations.length - 1; i += 1) {
        const s0 = stations[i]!;
        const s1 = stations[i + 1]!;
        stationPoint(s0, a[0], a[1], pA);
        stationPoint(s0, b[0], b[1], pB);
        stationPoint(s1, a[0], a[1], pC);
        stationPoint(s1, b[0], b[1], pD);
        e1.copy(pB).sub(pA);
        e2.copy(pC).sub(pA);
        nrm.copy(e1).cross(e2);
        if (nrm.lengthSq() < 1e-20) continue; // 退化段（缩放为 0 等）：不出零面积三角
        nrm.normalize();
        const base = positions.length / 3;
        for (const p of [pA, pB, pD, pC]) {
          positions.push(p.x, p.y, p.z);
          normals.push(nrm.x, nrm.y, nrm.z);
        }
        uvs.push(ringDist, s0.arc, ringDist + edgeLen, s0.arc, ringDist + edgeLen, s1.arc, ringDist, s1.arc);
        indices.push(base, base + 1, base + 2, base, base + 2, base + 3);
        faces.push([base, base + 1, base + 2, base + 3]);
      }
      ringDist += edgeLen;
    }
  }

  // 盖面：桥接孔环 → 耳切（合并环外环 CCW）。起盖朝 −tangent，末盖朝 +tangent。
  const merged = bridgeHoles(rings[0]!, rings.slice(1));
  const capTris = earClipRing(merged.map((r) => r.pt), true);
  // 合并环点数 = R + 2H（每孔两处桥端重复点）；无共线冗余时耳切恰得 (合并点数 − 2) = R + 2H − 2 个三角，
  // 与 Frame triOf 的盖面口径一致。
  const expectedCapTris = merged.length - 2;
  if (capTris.length === 0 || capTris.length / 3 !== expectedCapTris) {
    throw new SceneBakeError("props/contour-invalid", `${label}.outline + holes 无法三角化（自交或退化）`, {
      got: capTris.length / 3, expected: expectedCapTris,
    });
  }
  const addCap = (st: Station, flip: boolean): void => {
    const base = positions.length / 3;
    const n = flip ? nrm.copy(st.tangent).negate() : nrm.copy(st.tangent);
    const capNormal = n.clone();
    for (const ref of merged) {
      stationPoint(st, ref.pt[0], ref.pt[1], pA);
      positions.push(pA.x, pA.y, pA.z);
      normals.push(capNormal.x, capNormal.y, capNormal.z);
      uvs.push(ref.pt[0], ref.pt[1]);
    }
    for (let t = 0; t < capTris.length; t += 3) {
      const a = base + capTris[t]!;
      const b = base + capTris[t + 1]!;
      const c = base + capTris[t + 2]!;
      if (flip) indices.push(c, b, a);
      else indices.push(a, b, c);
      faces.push([a, b, c]);
    }
  };
  addCap(stations[0]!, true);
  addCap(stations[stations.length - 1]!, false);

  const geometry = new THREE.BufferGeometry();
  geometry.setAttribute("position", new THREE.Float32BufferAttribute(positions, 3));
  geometry.setAttribute("normal", new THREE.Float32BufferAttribute(normals, 3));
  geometry.setAttribute("uv", new THREE.Float32BufferAttribute(uvs, 2));
  geometry.setIndex(indices);
  declareSurfaceFaces(geometry, faces);
  geometry.computeBoundingBox();
  geometry.computeBoundingSphere();
  return geometry;
}

/** `extrude` 带 `path` 的老口径入口：读 params 后调用共用内核 `sweepProfileAlongPath`。 */
function sweepAlongPath(params: BuilderParams, outlineAll: readonly ContourPoint[]): THREE.BufferGeometry {
  return sweepProfileAlongPath({
    outline: outlineAll,
    holes: params["holes"],
    path: params["path"],
    pathResample: params["pathResample"],
    scale: params["scale"],
    twist: params["twist"],
    label: "extrude",
  });
}
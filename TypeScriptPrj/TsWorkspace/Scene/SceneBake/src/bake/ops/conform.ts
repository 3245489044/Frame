/**
 * 通用算子 `ops.conform`（B1-4）：把顶点贴合（Shrinkwrap）到声明式目标面。
 *
 * 目标面（`target`，可 JSON 往返的几何描述，与节点坐标系同系）：
 *   - `{ type: "plane", point, normal }`：平面；
 *   - `{ type: "cylinder", center?, axis?, radius }`：无限长圆柱（axis 缺省 "y"）；
 *   - `{ type: "lathe", axis?, profile: [[r, t], …] }`：旋转体母线（`r` 半径、`t` 轴向坐标，米），
 *     与 `lathe` 同口径；顶点按 (径向半径, 轴向坐标) 到母线折线的最近点贴合。
 *
 * 模式（`mode`）：
 *   - `"project"`（缺省）：所有顶点贴到目标面外法线方向 `offset` 处（板件/甲片随壳弯曲）；
 *   - `"outward"`：只把埋进（距目标面外法线方向不足 `offset`）的顶点顶到 `offset` 面，其余保持不动（贴花不埋头）。
 *
 * 三角数不变（`OPS_CONTRACTS.conform.triangleRule === "none"`）；位置改了 → 重算法线。
 */

import * as THREE from "three";
import { applyNormals } from "./normals.js";
import { SceneBakeError } from "../../errors.js";

export type ConformAxis = "x" | "y" | "z";
export type ConformMode = "project" | "outward";

export type ConformTarget =
  | { readonly type: "plane"; readonly point: readonly number[]; readonly normal: readonly number[] }
  | { readonly type: "cylinder"; readonly center?: readonly number[]; readonly axis?: ConformAxis; readonly radius: number }
  | { readonly type: "lathe"; readonly axis?: ConformAxis; readonly profile: readonly (readonly [number, number])[] };

export interface ConformOpOptions {
  readonly target: ConformTarget;
  readonly offset?: number;
  readonly mode?: ConformMode;
}

export interface ConformStats {
  readonly target: string;
  readonly mode: ConformMode;
  readonly offset: number;
  readonly vertices: number;
  readonly moved: number;
}

const AXIS_INDEX: Readonly<Record<ConformAxis, number>> = { x: 0, y: 1, z: 2 };

const fail: (code: string, message: string, detail?: unknown) => never = (code, message, detail) => {
  throw new SceneBakeError(code, message, detail);
};

function axisOf(value: unknown): ConformAxis {
  if (value === undefined) return "y";
  if (value !== "x" && value !== "y" && value !== "z") {
    fail("ops/param-invalid", 'ops.conform.target.axis 必须是 "x" | "y" | "z"', { axis: value });
  }
  return value;
}

function vec3Of(value: unknown, field: string): [number, number, number] {
  if (!Array.isArray(value) || value.length !== 3 || value.some((n) => typeof n !== "number" || !Number.isFinite(n))) {
    fail("ops/param-invalid", `ops.conform.target.${field} 必须是长度 3 的有限数数组`, { [field]: value });
  }
  return [value[0] as number, value[1] as number, value[2] as number];
}

interface SurfaceHit {
  /** 目标面上的点。 */
  readonly point: [number, number, number];
  /** 目标面外法线（单位向量）。 */
  readonly normal: [number, number, number];
}

/** 平面：点沿法线投影。 */
function planeHit(target: Extract<ConformTarget, { type: "plane" }>, p: readonly [number, number, number]): SurfaceHit {
  const n = vec3Of(target.normal, "normal");
  const len = Math.hypot(n[0], n[1], n[2]);
  if (!(len > 1e-12)) fail("ops/param-invalid", "ops.conform.target.normal 不能为零向量");
  const u: [number, number, number] = [n[0] / len, n[1] / len, n[2] / len];
  const o = vec3Of(target.point, "point");
  const d = (p[0] - o[0]) * u[0] + (p[1] - o[1]) * u[1] + (p[2] - o[2]) * u[2];
  return {
    point: [p[0] - d * u[0], p[1] - d * u[1], p[2] - d * u[2]],
    normal: u,
  };
}

/** 正交基：给定轴向，取另外两轴。 */
function perpIndices(axis: ConformAxis): [number, number] {
  const perp: number[] = [];
  for (let i = 0; i < 3; i += 1) if (i !== AXIS_INDEX[axis]) perp.push(i);
  return [perp[0]!, perp[1]!];
}

/** 圆柱：径向投影到半径圆上（顶点在轴心时径向不定 → 固定取 +perp0 方向，确定性）。 */
function cylinderHit(target: Extract<ConformTarget, { type: "cylinder" }>, p: readonly [number, number, number]): SurfaceHit {
  if (typeof target.radius !== "number" || !Number.isFinite(target.radius) || !(target.radius > 0)) {
    fail("ops/param-invalid", "ops.conform.target.radius 必须是正有限数", { radius: target.radius });
  }
  const axis = axisOf(target.axis);
  const [ui, vi] = perpIndices(axis);
  const ai = AXIS_INDEX[axis];
  const c = target.center === undefined ? [0, 0, 0] : vec3Of(target.center, "center");
  let du = p[ui]! - c[ui]!;
  let dv = p[vi]! - c[vi]!;
  let r = Math.hypot(du, dv);
  if (r < 1e-12) {
    du = 1;
    dv = 0;
    r = 1;
  }
  const nu = du / r;
  const nv = dv / r;
  const point: [number, number, number] = [p[0], p[1], p[2]];
  point[ai] = p[ai]!;
  point[ui] = c[ui]! + nu * target.radius;
  point[vi] = c[vi]! + nv * target.radius;
  for (let i = 0; i < 3; i += 1) if (i !== ai && i !== ui && i !== vi) point[i] = p[i]!;
  const normal: [number, number, number] = [0, 0, 0];
  normal[ui] = nu;
  normal[vi] = nv;
  return { point, normal };
}

/** 旋转体：在 (径向半径, 轴向坐标) 平面里找母线折线最近点，再还原到 3D。 */
function latheHit(target: Extract<ConformTarget, { type: "lathe" }>, p: readonly [number, number, number]): SurfaceHit {
  const profile = target.profile;
  if (!Array.isArray(profile) || profile.length < 2) {
    fail("ops/param-invalid", "ops.conform.target.profile 至少需要 2 个 [r, t] 点", { profile });
  }
  const pts: [number, number][] = [];
  let prevT = -Infinity;
  for (const entry of profile) {
    if (!Array.isArray(entry) || entry.length !== 2 || !Number.isFinite(entry[0]) || !Number.isFinite(entry[1])) {
      fail("ops/param-invalid", "ops.conform.target.profile 每项必须是 [r, t] 有限数", { entry });
    }
    const r = entry[0] as number;
    const t = entry[1] as number;
    if (!(r >= 0)) fail("ops/param-invalid", "ops.conform.target.profile 的半径必须 ≥ 0", { entry });
    if (!(t > prevT)) fail("ops/param-invalid", "ops.conform.target.profile 的 t 必须严格递增（同 lathe 口径）", { entry });
    prevT = t;
    pts.push([r, t]);
  }
  const axis = axisOf(target.axis);
  const ai = AXIS_INDEX[axis];
  const [ui, vi] = perpIndices(axis);
  let du = p[ui]!;
  let dv = p[vi]!;
  let r = Math.hypot(du, dv);
  if (r < 1e-12) {
    du = 1;
    dv = 0;
    r = 1;
  }
  const eu = du / r;
  const ev = dv / r;
  const t = p[ai]!;
  // 折线最近点（逐段投影，取最近；等距取先出现的一段 → 确定）。
  let bestDist = Infinity;
  let bestR = pts[0]![0];
  let bestT = pts[0]![1];
  let bestNr = 0;
  let bestNt = 1;
  for (let i = 0; i + 1 < pts.length; i += 1) {
    const [r0, t0] = pts[i]!;
    const [r1, t1] = pts[i + 1]!;
    const sr = r1 - r0;
    const st = t1 - t0;
    const len2 = sr * sr + st * st;
    let alpha = len2 > 1e-18 ? ((r - r0) * sr + (t - t0) * st) / len2 : 0;
    alpha = Math.max(0, Math.min(1, alpha));
    const pr = r0 + sr * alpha;
    const pt = t0 + st * alpha;
    const dist = (r - pr) * (r - pr) + (t - pt) * (t - pt);
    if (dist < bestDist - 1e-18) {
      bestDist = dist;
      bestR = pr;
      bestT = pt;
      // 2D 外法线：把母线切向 (sr, st) 顺时针转 90° → (st, −sr)（r 轴向外）。
      const nlen = Math.hypot(sr, st);
      bestNr = nlen > 1e-18 ? st / nlen : 1;
      bestNt = nlen > 1e-18 ? -sr / nlen : 0;
    }
  }
  const point: [number, number, number] = [p[0], p[1], p[2]];
  point[ui] = eu * bestR;
  point[vi] = ev * bestR;
  point[ai] = bestT;
  const normal: [number, number, number] = [0, 0, 0];
  normal[ui] = eu * bestNr;
  normal[vi] = ev * bestNr;
  normal[ai] = bestNt;
  const nlen = Math.hypot(normal[0], normal[1], normal[2]);
  if (nlen > 1e-12) {
    normal[0] /= nlen;
    normal[1] /= nlen;
    normal[2] /= nlen;
  } else {
    normal[ai] = 1;
  }
  return { point, normal };
}

function hitOf(target: ConformTarget, p: readonly [number, number, number]): SurfaceHit {
  const type = (target as { type?: unknown }).type;
  if (type === "plane") return planeHit(target as Extract<ConformTarget, { type: "plane" }>, p);
  if (type === "cylinder") return cylinderHit(target as Extract<ConformTarget, { type: "cylinder" }>, p);
  if (type === "lathe") return latheHit(target as Extract<ConformTarget, { type: "lathe" }>, p);
  fail("ops/param-invalid", 'ops.conform.target.type 必须是 "plane" | "cylinder" | "lathe"', { type });
}

/** 施加 `ops.conform`：逐顶点贴合目标面 + offset（沿外法线），重算法线。 */
export function applyConform(geometry: THREE.BufferGeometry, options: ConformOpOptions): THREE.BufferGeometry {
  const target = options?.target;
  if (!target || typeof target !== "object") fail("ops/param-invalid", "ops.conform 需要 target 对象");
  const offset = options.offset ?? 0;
  if (typeof offset !== "number" || !Number.isFinite(offset) || offset < 0 || offset > 10) {
    fail("ops/param-invalid", "ops.conform.offset 必须是 [0, 10] 的有限数（米）", { offset });
  }
  const mode: ConformMode = options.mode ?? "project";
  if (mode !== "project" && mode !== "outward") {
    fail("ops/param-invalid", 'ops.conform.mode 必须是 "project" | "outward"', { mode });
  }
  const src = geometry.getAttribute("position") as THREE.BufferAttribute | undefined;
  if (!src) fail("ops/param-invalid", "ops.conform 需要 position 属性");

  const out = geometry.clone();
  const position = out.getAttribute("position") as THREE.BufferAttribute;
  let moved = 0;
  for (let i = 0; i < position.count; i += 1) {
    const p: [number, number, number] = [position.getX(i), position.getY(i), position.getZ(i)];
    const hit = hitOf(target, p);
    const tx = hit.point[0] + hit.normal[0] * offset;
    const ty = hit.point[1] + hit.normal[1] * offset;
    const tz = hit.point[2] + hit.normal[2] * offset;
    if (mode === "outward") {
      // 沿外法线的已占高度：δ = (p − 目标面点)·n − offset；δ ≥ 0 已在外侧 → 不动。
      const delta = (p[0] - hit.point[0]) * hit.normal[0] + (p[1] - hit.point[1]) * hit.normal[1] + (p[2] - hit.point[2]) * hit.normal[2] - offset;
      if (delta >= 0) continue;
    }
    if (Math.abs(tx - p[0]) + Math.abs(ty - p[1]) + Math.abs(tz - p[2]) > 1e-12) moved += 1;
    position.setXYZ(i, tx, ty, tz);
  }
  position.needsUpdate = true;
  const shaded = applyNormals(out, { autoSmooth: false });

  const stats: ConformStats = {
    target: String((target as { type?: unknown }).type),
    mode,
    offset,
    vertices: position.count,
    moved,
  };
  shaded.userData = { ...shaded.userData, conformStats: stats };
  return shaded;
}
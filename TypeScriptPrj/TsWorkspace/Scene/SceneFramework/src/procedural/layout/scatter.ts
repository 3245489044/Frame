/**
 * 统一空间采样内核（`sampleScatter`）：变半径蓝噪声（活跃表 + 背景网格）。
 *
 * - 强度 `lambda(p)` 归一化后决定局部半径：`radius(p)` 越小越密；调用方通常给
 *   `radius(p) = max(rMin, r0·√(λ_ref / λ(p)))`（见 `densityRadius`）；
 * - 种子点按 `lambda(p) / λ_max` 重要性接受；后续候选在活跃点 `[r, 2r]` 环内产生；
 * - 接受条件：域内 → `accept(p)` 二阶守卫 → `lambda > 0` → 与既有样本距离 ≥ max(r_new, r_existing)；
 * - 拒绝原因逐桶计数（`outside / tooClose / accept / cap / lowLambda`），禁止静默吞失败；
 * - 纯函数 + 显式 `rng`：同请求同结果；不读全局、不碰 THREE。
 */

import type { Rng } from "../rng.js";
import type {
  RejectReason,
  RejectReasons,
  ScatterPoint,
  ScatterRequest,
  ScatterResult,
  Vec2,
} from "./types.js";

const DEFAULT_K = 24;
const DEFAULT_SEED_ATTEMPTS = 64;
const HARD_POINT_CAP = 200_000;

function emptyRejects(): Record<RejectReason, number> {
  return { outside: 0, tooClose: 0, accept: 0, cap: 0, lowLambda: 0 };
}

/** 变半径公式：`r(p) = max(rMin, r0 · √(λ_ref / max(λ(p), ε)))`。 */
export function densityRadius(lambda: number, lambdaRef: number, r0: number, rMin = 0): number {
  const lam = Number.isFinite(lambda) && lambda > 0 ? lambda : 1e-9;
  const ref = Number.isFinite(lambdaRef) && lambdaRef > 0 ? lambdaRef : 1;
  const base = r0 > 0 ? r0 : 1;
  const r = base * Math.sqrt(ref / lam);
  return Math.max(rMin, r);
}

/** 估算域内 λ 上界（粗网格采样 + 裕量），同时给出容量上限。 */
function estimateLambdaMax<Ctx>(req: ScatterRequest<Ctx>, samples = 12): number {
  const { min, max, accept } = req.domain;
  let lamMax = 0;
  for (let iz = 0; iz < samples; iz += 1) {
    for (let ix = 0; ix < samples; ix += 1) {
      const x = min.x + ((ix + 0.5) / samples) * (max.x - min.x);
      const z = min.z + ((iz + 0.5) / samples) * (max.z - min.z);
      const p = { x, z };
      if (accept && !accept(p)) continue;
      const lam = req.lambda(p, req.ctx);
      if (Number.isFinite(lam) && lam > lamMax) lamMax = lam;
    }
  }
  return lamMax;
}

function estimateMinRadius<Ctx>(req: ScatterRequest<Ctx>, samples = 8): number {
  const { min, max, accept } = req.domain;
  let rMin = Number.POSITIVE_INFINITY;
  for (let iz = 0; iz < samples; iz += 1) {
    for (let ix = 0; ix < samples; ix += 1) {
      const x = min.x + ((ix + 0.5) / samples) * (max.x - min.x);
      const z = min.z + ((iz + 0.5) / samples) * (max.z - min.z);
      const p = { x, z };
      if (accept && !accept(p)) continue;
      const lam = req.lambda(p, req.ctx);
      if (!(lam > 0)) continue;
      const r = req.radius(p, req.ctx);
      if (Number.isFinite(r) && r > 0 && r < rMin) rMin = r;
    }
  }
  return Number.isFinite(rMin) ? rMin : Math.sqrt((max.x - min.x) * (max.z - min.z)) / 32;
}

/**
 * 变半径 Bridson 采样。
 *
 * 复杂度约 O(N)（邻格查找；当局部半径跨度极大导致邻格范围 > 8 时退回线性扫描，仍保证正确性）。
 */
export function sampleScatter<Ctx = unknown>(req: ScatterRequest<Ctx>): ScatterResult {
  const { domain, rng } = req;
  const width = domain.max.x - domain.min.x;
  const depth = domain.max.z - domain.min.z;
  const rejectReasons = emptyRejects();
  if (!(width > 0) || !(depth > 0)) {
    return { points: [], rejectReasons, attempts: 0, lambdaMax: 0 };
  }
  const lambdaMax = estimateLambdaMax(req);
  if (!(lambdaMax > 0)) {
    rejectReasons.lowLambda += 1;
    return { points: [], rejectReasons, attempts: 0, lambdaMax: 0 };
  }
  const rMin = estimateMinRadius(req);
  const cap = Math.max(1, Math.min(HARD_POINT_CAP, Math.floor(req.maxPoints ?? HARD_POINT_CAP)));
  const k = Math.max(1, Math.floor(req.k ?? DEFAULT_K));
  const seedAttempts = Math.max(1, Math.floor(req.seedAttempts ?? DEFAULT_SEED_ATTEMPTS));

  const points: ScatterPoint[] = [];
  const radii: number[] = [];
  const active: number[] = [];
  let attempts = 0;

  // 背景网格：单元边长 = rMin / √2（单格至多一个样本的保守取值）；用 Map 只存被占格。
  const cell = Math.max(rMin / Math.SQRT2, 1e-6);
  const grid = new Map<string, number[]>();
  const cellKey = (cx: number, cz: number): string => `${cx},${cz}`;
  const cellOf = (p: Vec2): [number, number] => [Math.floor((p.x - domain.min.x) / cell), Math.floor((p.z - domain.min.z) / cell)];

  const inRect = (p: Vec2): boolean =>
    p.x >= domain.min.x && p.x <= domain.max.x && p.z >= domain.min.z && p.z <= domain.max.z;

  const tooClose = (p: Vec2, r: number): boolean => {
    // 需要检查的邻域半径 = max(rNew, rMaxExisting)；用 rMin 估的格宽，跨度 = ceil(range / cell)。
    let rMax = r;
    for (let i = 0; i < radii.length; i += 1) if (radii[i]! > rMax) rMax = radii[i]!;
    const range = Math.ceil(rMax / cell);
    if (range > 8) {
      for (let i = 0; i < points.length; i += 1) {
        const q = points[i]!;
        const d = Math.hypot(q.p.x - p.x, q.p.z - p.z);
        if (d < Math.max(r, radii[i]!)) return true;
      }
      return false;
    }
    const [cx0, cz0] = cellOf(p);
    for (let dz = -range; dz <= range; dz += 1) {
      for (let dx = -range; dx <= range; dx += 1) {
        const bucket = grid.get(cellKey(cx0 + dx, cz0 + dz));
        if (!bucket) continue;
        for (const index of bucket) {
          const q = points[index]!;
          const d = Math.hypot(q.p.x - p.x, q.p.z - p.z);
          if (d < Math.max(r, radii[index]!)) return true;
        }
      }
    }
    return false;
  };

  const emit = (p: Vec2, lam: number, r: number): void => {
    const index = points.length;
    points.push({ p, heading: rng.next() * Math.PI * 2, localLambda: lam });
    radii.push(r);
    const [cx, cz] = cellOf(p);
    const key = cellKey(cx, cz);
    const bucket = grid.get(key);
    if (bucket) bucket.push(index);
    else grid.set(key, [index]);
    active.push(index);
  };

  // ── ① 首个种子：域内均匀 → accept → λ 重要性接受 → 距离检查 ───────────────
  for (let attempt = 0; attempt < seedAttempts; attempt += 1) {
    attempts += 1;
    const p: Vec2 = {
      x: domain.min.x + rng.next() * width,
      z: domain.min.z + rng.next() * depth,
    };
    if (!inRect(p) || (domain.accept && !domain.accept(p))) {
      rejectReasons.outside += 1;
      continue;
    }
    if (req.accept && !req.accept(p, req.ctx)) {
      rejectReasons.accept += 1;
      continue;
    }
    const lam = req.lambda(p, req.ctx);
    if (!(Number.isFinite(lam) && lam > 0)) {
      rejectReasons.lowLambda += 1;
      continue;
    }
    if (rng.next() > lam / lambdaMax) {
      rejectReasons.lowLambda += 1;
      continue;
    }
    const r = Math.max(1e-9, req.radius(p, req.ctx) || rMin);
    emit(p, lam, r);
    break;
  }

  // ── ② 活跃表扩展 ───────────────────────────────────────────────────────────
  outer: while (active.length > 0) {
    if (points.length >= cap) {
      rejectReasons.cap += 1;
      break;
    }
    const activeIndex = Math.floor(rng.next() * active.length) % active.length;
    const originIndex = active[activeIndex]!;
    const origin = points[originIndex]!;
    const rOrigin = radii[originIndex]!;
    let placed = false;
    for (let i = 0; i < k; i += 1) {
      attempts += 1;
      const angle = rng.next() * Math.PI * 2;
      const distance = rOrigin * Math.sqrt(1 + 3 * rng.next()); // [r, 2r]
      const p: Vec2 = {
        x: origin.p.x + Math.cos(angle) * distance,
        z: origin.p.z + Math.sin(angle) * distance,
      };
      if (!inRect(p) || (domain.accept && !domain.accept(p))) {
        rejectReasons.outside += 1;
        continue;
      }
      if (req.accept && !req.accept(p, req.ctx)) {
        rejectReasons.accept += 1;
        continue;
      }
      const lam = req.lambda(p, req.ctx);
      if (!(Number.isFinite(lam) && lam > 0)) {
        rejectReasons.lowLambda += 1;
        continue;
      }
      const r = Math.max(1e-9, req.radius(p, req.ctx) || rMin);
      if (tooClose(p, r)) {
        rejectReasons.tooClose += 1;
        continue;
      }
      emit(p, lam, r);
      placed = true;
      break;
    }
    if (!placed) {
      // 末尾元素补位（O(1) 移除，顺序不影响后续 rng 消费）。
      const last = active.pop()!;
      if (activeIndex < active.length) active[activeIndex] = last;
    }
    if (points.length >= cap) {
      rejectReasons.cap += 1;
      break outer;
    }
  }

  return { points, rejectReasons, attempts, lambdaMax };
}

/** 汇总拒绝总数（读数用）。 */
export function totalRejects(reasons: RejectReasons): number {
  return reasons.outside + reasons.tooClose + reasons.accept + reasons.cap + reasons.lowLambda;
}

/** 无 Rng 的场景下按点序给出确定性朝向（未用：保留给算术回放）。 */
export function headingFromIndex(index: number): number {
  return ((index * 397) % 360) * (Math.PI / 180);
}

export type { Rng };
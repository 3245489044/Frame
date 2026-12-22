/**
 * 几何内核 · 屋面参数域（RoofSurface，屋面通用基础框架 P1）。
 *
 * 屋面几何的唯一真源：一块连续参数曲面，由若干 `RoofPatch`（坡面片）拼成：
 * - 相邻 patch 的折线边界是**同一个 `RoofSurfaceEdge` 对象引用**（段 k 的脊边 === 段 k+1 的檐边），
 *   不再各自做插值得到"数值上恰好相等"的两条边；
 * - 每个 patch 携带 `SurfaceDomain`：`(s 沿檐 ∈ [0,1], r 沿坡水平距离 ∈ [0, run]) → 世界点 / 法线 /
 *   上坡向`，以及反算入口 `paramOf(u, v)`——板落位、门禁、裁切共用同一个参数域；
 * - 举折分段支持两种声明：
 *   1) `segmentation`：**米制断点** `breaks`（从檐口起算的水平进深，米；末项 = 坡面 run）与逐段坡角带 `bands`；
 *   2) 旧 `curvatureSegments`（归一化 `t`）：按 `t × run` 换算成米制断点（兼容旧调用）。
 *
 * 说明：`RoofPlane` 仍是下游（屋脊线 / 檐口线 / 层构造）消费的平面视图；它是本模块 patch 的派生投影，
 * 附带 `domain / face / eaveEdgeId / ridgeEdgeId` 字段。举折段的 `run` 为**本段折线进深**（从本段檐到折点），
 * 不是整坡进深。
 *
 * 纯函数、零 THREE、零随机。
 */

import { rectCenter, rectU1, rectV1, type Rect2 } from './rect.js';
import type { Vec2 } from './frame.js';

const EPS = 1e-9;

export type RoofKind = 'flat' | 'gable' | 'hip' | 'pyramid' | 'shed';

/** 举折分段（归一化 t）：t 为坡面相对位置（0 = 檐口，1 = 脊线），段内坡板俯仰取 pitchBand。 */
export interface RoofCurvatureSegment {
  readonly t: number;
  readonly pitchBand: readonly [number, number];
}

/** 米制分段声明：breaks = 各段界沿坡水平距离（米，从檐口起算，升序，末项 = 坡面 run）；bands 与段数一致。 */
export interface RoofRunSegmentation {
  readonly breaks: readonly number[];
  readonly bands: readonly (readonly [number, number])[];
}

export interface RoofSpec {
  readonly kind: RoofKind;
  /** 挑檐外扩（米），默认 0。 */
  readonly overhang?: number;
  /** 双坡屋脊轴向；缺省沿长边。 */
  readonly ridgeAxis?: 'u' | 'v';
  /** 坡面剖线：直线坡 / 举折（多段折线坡）。 */
  readonly curvature?: 'none' | 'juzhe';
  /** 举折分段表（归一化 t，兼容旧调用）。 */
  readonly curvatureSegments?: readonly RoofCurvatureSegment[];
  /** 米制分段（优先于 curvatureSegments）：用于"整除举折"等由板幅反推段界的求解结果。 */
  readonly segmentation?: RoofRunSegmentation;
}

/** 屋面共享边：同一几何边界在相邻 patch 之间是同一个对象引用（id 仅作观测键）。 */
export interface RoofSurfaceEdge {
  readonly id: string;
  readonly start: Vec2;
  readonly end: Vec2;
}

/** 屋面参数域：s ∈ [0,1] 沿檐；r ∈ [0, run] 沿坡水平距离（檐口 0，脊线 = run）。 */
export interface SurfaceDomain {
  /** 本 patch 折线进深（檐 → 本段脊/折点），米。 */
  readonly run: number;
  /** 本 patch 坡角（弧度）。 */
  readonly pitch: number;
  /** 本 patch 斜长（米）。 */
  readonly slopeLen: number;
  /** 参数域 (s, r) → 平面点 + 标高。r 允许超出 [0, run]（沿坡延长面，用于搭接带与门禁反算）。 */
  pointAt(s: number, r: number): { readonly u: number; readonly v: number; readonly y: number };
  /** (s) 处坡面檐→脊的水平上坡单位向量。 */
  upslopeAt(s: number): Vec2;
  /** (s, r) 处坡面外法线（朝上，世界坐标系：u/v/y）。 */
  normalAt(s: number, r: number): { readonly u: number; readonly v: number; readonly y: number };
  /** 平面点 → 参数域（r 为沿坡水平距离；s 按该 r 处宽度归一；inside = 落在 [0,run]×[0,1] 容差内）。 */
  paramOf(u: number, v: number): { readonly s: number; readonly r: number; readonly inside: boolean };
}

export interface RoofPlane {
  readonly id: string;
  readonly kind: 'quad' | 'triangle';
  /** 檐线起止（平面）。 */
  readonly eaveStart: Vec2;
  readonly eaveEnd: Vec2;
  /** 脊线起止；三角面时两者相同。 */
  readonly ridgeStart: Vec2;
  readonly ridgeEnd: Vec2;
  readonly eaveY: number;
  readonly ridgeY: number;
  /** 檐到脊的水平投影距离与竖直抬升（米）。 */
  readonly run: number;
  readonly rise: number;
  /** 坡角（弧度）。 */
  readonly pitch: number;
  /** 坡面斜长（檐线中心到脊线中心）。 */
  readonly slopeLen: number;
  readonly eaveWidth: number;
  readonly ridgeWidth: number;
  /** 举折分段：该子坡面在原始坡面上的 t 区间（缺省 = 整坡）。 */
  readonly tRange?: readonly [number, number];
  /** 举折段序（0 = 檐段）；非举折坡面缺省。 */
  readonly segment?: number;
  /** 举折段配板俯仰带（弧度）；选择器只在此带内选坡板。 */
  readonly pitchBand?: readonly [number, number];
  /** 屋面主坡面名（front / back / left / right / main）；facet 标识。 */
  readonly face?: string;
  /** 所属屋面曲面 id。 */
  readonly surfaceId?: string;
  /** 檐边 / 脊边在 `RoofSurface.edges` 里的共享边 id（段 k 的 ridgeEdgeId === 段 k+1 的 eaveEdgeId）。 */
  readonly eaveEdgeId?: string;
  readonly ridgeEdgeId?: string;
  /** 参数域（由 `solveRoofSurface` 挂载；手工构造的 plane 缺省）。 */
  readonly domain?: SurfaceDomain;
}

export interface RoofPatch {
  readonly id: string;
  readonly face: string;
  readonly segment: number;
  readonly plane: RoofPlane;
  /** 檐边对象（与上一段的 ridge 是同一对象引用）。 */
  readonly eave: RoofSurfaceEdge;
  /** 脊边对象（与下一段的 eave 是同一对象引用；末段 = 屋脊线）。 */
  readonly ridge: RoofSurfaceEdge;
  readonly pitchBand?: readonly [number, number];
  /** 本段檐口标高 / 脊（折点）标高。 */
  readonly eaveY: number;
  readonly ridgeY: number;
}

export interface RoofSurface {
  readonly id: string;
  readonly patches: readonly RoofPatch[];
  readonly edgeById: ReadonlyMap<string, RoofSurfaceEdge>;
}

function dist(a: Vec2, b: Vec2): number {
  return Math.hypot(b.u - a.u, b.v - a.v);
}

function lerp(a: Vec2, b: Vec2, t: number): Vec2 {
  return { u: a.u + (b.u - a.u) * t, v: a.v + (b.v - a.v) * t };
}

interface BaseFace {
  readonly id: string;
  readonly kind: 'quad' | 'triangle';
  readonly eaveStart: Vec2;
  readonly eaveEnd: Vec2;
  readonly ridgeStart: Vec2;
  readonly ridgeEnd: Vec2;
  readonly run: number;
  readonly slopeRatio: number;
}

/** 屋面拓扑：矩形轮廓 + 屋面类型 → 基础坡面（每面一条檐线 / 脊线）。 */
function buildBaseFaces(rect: Rect2, spec: RoofSpec): BaseFace[] {
  const oh = Math.max(0, spec.overhang ?? 0);
  const u0 = rect.u0 - oh;
  const v0 = rect.v0 - oh;
  const u1 = rectU1(rect) + oh;
  const v1 = rectV1(rect) + oh;
  const L = u1 - u0;
  const D = v1 - v0;
  const c = rectCenter(rect);
  const faces: BaseFace[] = [];

  switch (spec.kind) {
    case 'flat':
      return faces;
    case 'gable': {
      const axis = spec.ridgeAxis ?? (L >= D ? 'u' : 'v');
      if (axis === 'u') {
        const run = D / 2;
        faces.push(
          { id: 'front', kind: 'quad', eaveStart: { u: u0, v: v0 }, eaveEnd: { u: u1, v: v0 }, ridgeStart: { u: u0, v: c.v }, ridgeEnd: { u: u1, v: c.v }, run, slopeRatio: 0 },
          { id: 'back', kind: 'quad', eaveStart: { u: u1, v: v1 }, eaveEnd: { u: u0, v: v1 }, ridgeStart: { u: u1, v: c.v }, ridgeEnd: { u: u0, v: c.v }, run, slopeRatio: 0 },
        );
      } else {
        const run = L / 2;
        faces.push(
          { id: 'left', kind: 'quad', eaveStart: { u: u0, v: v1 }, eaveEnd: { u: u0, v: v0 }, ridgeStart: { u: c.u, v: v1 }, ridgeEnd: { u: c.u, v: v0 }, run, slopeRatio: 0 },
          { id: 'right', kind: 'quad', eaveStart: { u: u1, v: v0 }, eaveEnd: { u: u1, v: v1 }, ridgeStart: { u: c.u, v: v0 }, ridgeEnd: { u: c.u, v: v1 }, run, slopeRatio: 0 },
        );
      }
      return faces;
    }
    case 'hip': {
      const axis = spec.ridgeAxis ?? (L >= D ? 'u' : 'v');
      if (axis === 'u') {
        const run = D / 2;
        const ridgeHalf = Math.max(0, L / 2 - run);
        const r0 = { u: Math.max(u0 + run, c.u - ridgeHalf), v: c.v };
        const r1 = { u: Math.min(u1 - run, c.u + ridgeHalf), v: c.v };
        faces.push(
          { id: 'front', kind: 'quad', eaveStart: { u: u0, v: v0 }, eaveEnd: { u: u1, v: v0 }, ridgeStart: { u: r0.u, v: r0.v }, ridgeEnd: { u: r1.u, v: r1.v }, run, slopeRatio: 0 },
          { id: 'back', kind: 'quad', eaveStart: { u: u1, v: v1 }, eaveEnd: { u: u0, v: v1 }, ridgeStart: { u: r1.u, v: r1.v }, ridgeEnd: { u: r0.u, v: r0.v }, run, slopeRatio: 0 },
          { id: 'left', kind: 'triangle', eaveStart: { u: u0, v: v1 }, eaveEnd: { u: u0, v: v0 }, ridgeStart: r0, ridgeEnd: r0, run, slopeRatio: 0 },
          { id: 'right', kind: 'triangle', eaveStart: { u: u1, v: v0 }, eaveEnd: { u: u1, v: v1 }, ridgeStart: r1, ridgeEnd: r1, run, slopeRatio: 0 },
        );
      } else {
        const run = L / 2;
        const ridgeHalf = Math.max(0, D / 2 - run);
        const r0 = { u: c.u, v: Math.max(v0 + run, c.v - ridgeHalf) };
        const r1 = { u: c.u, v: Math.min(v1 - run, c.v + ridgeHalf) };
        faces.push(
          { id: 'left', kind: 'quad', eaveStart: { u: u0, v: v1 }, eaveEnd: { u: u0, v: v0 }, ridgeStart: { u: r0.u, v: r0.v }, ridgeEnd: { u: r1.u, v: r1.v }, run, slopeRatio: 0 },
          { id: 'right', kind: 'quad', eaveStart: { u: u1, v: v0 }, eaveEnd: { u: u1, v: v1 }, ridgeStart: { u: r1.u, v: r1.v }, ridgeEnd: { u: r0.u, v: r0.v }, run, slopeRatio: 0 },
          { id: 'front', kind: 'triangle', eaveStart: { u: u0, v: v0 }, eaveEnd: { u: u1, v: v0 }, ridgeStart: r0, ridgeEnd: r0, run, slopeRatio: 0 },
          { id: 'back', kind: 'triangle', eaveStart: { u: u1, v: v1 }, eaveEnd: { u: u0, v: v1 }, ridgeStart: r1, ridgeEnd: r1, run, slopeRatio: 0 },
        );
      }
      return faces;
    }
    case 'pyramid': {
      const apex = { u: c.u, v: c.v };
      const facesRaw: BaseFace[] = [
        { id: 'front', kind: 'triangle', eaveStart: { u: u0, v: v0 }, eaveEnd: { u: u1, v: v0 }, ridgeStart: apex, ridgeEnd: apex, run: 0, slopeRatio: 0 },
        { id: 'back', kind: 'triangle', eaveStart: { u: u1, v: v1 }, eaveEnd: { u: u0, v: v1 }, ridgeStart: apex, ridgeEnd: apex, run: 0, slopeRatio: 0 },
        { id: 'left', kind: 'triangle', eaveStart: { u: u0, v: v1 }, eaveEnd: { u: u0, v: v0 }, ridgeStart: apex, ridgeEnd: apex, run: 0, slopeRatio: 0 },
        { id: 'right', kind: 'triangle', eaveStart: { u: u1, v: v0 }, eaveEnd: { u: u1, v: v1 }, ridgeStart: apex, ridgeEnd: apex, run: 0, slopeRatio: 0 },
      ];
      // 每面的真实水平进深 = 檐线中点到顶点的距离（而非 min(L,D)/2：非正方形底时二者不等）。
      return facesRaw.map((f) => ({ ...f, run: dist(lerp(f.eaveStart, f.eaveEnd, 0.5), apex) }));
    }
    case 'shed': {
      faces.push({
        id: 'main', kind: 'quad',
        eaveStart: { u: u0, v: v0 }, eaveEnd: { u: u1, v: v0 },
        ridgeStart: { u: u0, v: v1 }, ridgeEnd: { u: u1, v: v1 },
        run: D, slopeRatio: 0,
      });
      return faces;
    }
  }
}

function makeDomain(plane: RoofPlane): SurfaceDomain {
  const { run, pitch, eaveY, rise, eaveWidth, ridgeWidth } = plane;
  const eaveMid = lerp(plane.eaveStart, plane.eaveEnd, 0.5);
  const ridgeMid = lerp(plane.ridgeStart, plane.ridgeEnd, 0.5);
  const du = ridgeMid.u - eaveMid.u;
  const dv = ridgeMid.v - eaveMid.v;
  const dlen = Math.hypot(du, dv);
  const upHat: Vec2 = dlen > EPS ? { u: du / dlen, v: dv / dlen } : { u: 0, v: 1 };
  const eaveDir = { u: plane.eaveEnd.u - plane.eaveStart.u, v: plane.eaveEnd.v - plane.eaveStart.v };
  const eaveLen = Math.hypot(eaveDir.u, eaveDir.v);
  const eaveHat: Vec2 = eaveLen > EPS ? { u: eaveDir.u / eaveLen, v: eaveDir.v / eaveLen } : { u: 1, v: 0 };
  const cosP = Math.cos(pitch);
  const sinP = Math.sin(pitch);
  const safeRun = Math.max(EPS, run);

  return {
    run,
    pitch,
    slopeLen: plane.slopeLen,
    pointAt(s, r) {
      const e = lerp(plane.eaveStart, plane.eaveEnd, s);
      const g = lerp(plane.ridgeStart, plane.ridgeEnd, s);
      const k = r / safeRun;
      return { u: e.u + (g.u - e.u) * k, v: e.v + (g.v - e.v) * k, y: eaveY + rise * k };
    },
    upslopeAt() {
      return upHat;
    },
    normalAt() {
      return { u: -upHat.u * sinP, v: -upHat.v * sinP, y: cosP };
    },
    paramOf(u, v) {
      const ru = u - eaveMid.u;
      const rv = v - eaveMid.v;
      const r = ru * upHat.u + rv * upHat.v;
      const lateral = ru * eaveHat.u + rv * eaveHat.v;
      const widthAtR = eaveWidth + (ridgeWidth - eaveWidth) * (r / safeRun);
      const s = Math.abs(widthAtR) > EPS ? 0.5 + lateral / widthAtR : 0.5;
      const tolR = 0.02;
      const inside = r >= -tolR && r <= run + tolR && s >= -0.02 && s <= 1.02;
      return { s, r, inside };
    },
  };
}

function makePlaneFromBounds(
  id: string,
  kind: 'quad' | 'triangle',
  eaveStart: Vec2,
  eaveEnd: Vec2,
  ridgeStart: Vec2,
  ridgeEnd: Vec2,
  eaveY: number,
  run: number,
  riseRatio: number,
): RoofPlane {
  const rise = run * riseRatio;
  const slopeLen = Math.hypot(run, rise);
  return {
    id,
    kind,
    eaveStart,
    eaveEnd,
    ridgeStart,
    ridgeEnd,
    eaveY,
    ridgeY: eaveY + rise,
    run,
    rise,
    pitch: Math.atan2(rise, Math.max(EPS, run)),
    slopeLen,
    eaveWidth: dist(eaveStart, eaveEnd),
    ridgeWidth: dist(ridgeStart, ridgeEnd),
  };
}

/** 单坡面的分段方案：breaks（米制，末项 = 坡面 run）与 bands（逐段坡角带）。 */
function segmentationOf(face: BaseFace, spec: RoofSpec): { breaks: number[]; bands: readonly (readonly [number, number])[]; legacy: boolean } | null {
  const R = face.run;
  if (!(R > EPS)) return null;
  if (spec.segmentation) {
    const bands = spec.segmentation.bands;
    const raw = [...spec.segmentation.breaks].sort((a, b) => a - b);
    if (raw.length === 0 || raw.length !== bands.length) return null;
    const breaks = raw.map((b) => Math.min(R, Math.max(0, b)));
    breaks[breaks.length - 1] = R;
    return { breaks, bands, legacy: false };
  }
  if (spec.curvature === 'juzhe' && spec.curvatureSegments && spec.curvatureSegments.length > 0) {
    const sorted = [...spec.curvatureSegments].sort((a, b) => a.t - b.t);
    // 旧语义：第 k 项是第 k 段的**起点 t**（首项 0），末段到 1。换算成段界：t_1..t_{n-1}, 1。
    const breaks = sorted.slice(1).map((s) => Math.min(R, Math.max(0, s.t * R)));
    breaks.push(R);
    return { breaks, bands: sorted.map((s) => s.pitchBand), legacy: true };
  }
  return null;
}

/**
 * 屋面曲面求解：矩形 + 屋面类型 + 分段声明 → `RoofSurface`（共享边界 patch 集合）。
 *
 * 约定：
 * - 每段坡角 = `band` 中点（`tan` 起坡），`rise_k = run_k · tan(pitch_k)`，段端点按累计 rise 衔接；
 * - 段值 `run_k = breaks[k] − breaks[k−1]`（米制折线进深）；
 * - 段边界 `RoofSurfaceEdge` 只建一次，段 k 的 `ridge` 与段 k+1 的 `eave` 是同一对象。
 */
export function solveRoofSurface(rect: Rect2, spec: RoofSpec, eaveY: number, slopeRatio: number, surfaceId = 'roof'): RoofSurface {
  const faces = buildBaseFaces(rect, spec);
  const patches: RoofPatch[] = [];
  const edgeById = new Map<string, RoofSurfaceEdge>();

  for (const face of faces) {
    const seg = segmentationOf(face, spec);
    const bands = seg ? seg.bands : [[Math.atan(Math.max(0, slopeRatio)), Math.atan(Math.max(0, slopeRatio))] as const];
    const breaks = seg ? seg.breaks : [face.run];
    const R = face.run;
    // 共享边界边：edges[0] = 檐边，edges[k] = 第 k 条折线/脊边（k = 1..n）。
    const edges: RoofSurfaceEdge[] = [];
    for (let k = 0; k <= breaks.length; k += 1) {
      const r = k === 0 ? 0 : breaks[k - 1]!;
      const start = lerp(face.eaveStart, face.ridgeStart, r / Math.max(EPS, R));
      const end = lerp(face.eaveEnd, face.ridgeEnd, r / Math.max(EPS, R));
      const id = `${surfaceId}.${face.id}:${k === 0 ? 'eave' : k === breaks.length ? 'ridge' : `seam${k}`}`;
      const edge: RoofSurfaceEdge = { id, start, end };
      edges.push(edge);
      edgeById.set(id, edge);
    }

    let runningY = eaveY;
    let prevR = 0;
    for (let k = 0; k < breaks.length; k += 1) {
      const rBound = breaks[k]!;
      const run = rBound - prevR;
      if (run <= EPS) continue;
      const band = bands[k] ?? bands[bands.length - 1]!;
      const segPitch = Math.max(0, (band[0] + band[1]) / 2);
      const ratio = Math.tan(segPitch);
      const multi = breaks.length > 1;
      const id = multi ? `${face.id}#seg${k}` : face.id;
      const base = makePlaneFromBounds(id, face.kind, edges[k]!.start, edges[k]!.end, edges[k + 1]!.start, edges[k + 1]!.end, runningY, run, ratio);
      const plane0: RoofPlane = {
        ...base,
        ...(multi ? { tRange: [prevR / Math.max(EPS, R), rBound / Math.max(EPS, R)] as const, segment: k, pitchBand: band } : {}),
        face: face.id,
        surfaceId,
        eaveEdgeId: edges[k]!.id,
        ridgeEdgeId: edges[k + 1]!.id,
      };
      const plane: RoofPlane = { ...plane0, domain: makeDomain(plane0) };
      patches.push({
        id: plane.id,
        face: face.id,
        segment: k,
        plane,
        eave: edges[k]!,
        ridge: edges[k + 1]!,
        ...(multi ? { pitchBand: band } : {}),
        eaveY: plane.eaveY,
        ridgeY: plane.ridgeY,
      });
      runningY = plane.ridgeY;
      prevR = rBound;
    }
  }
  return { id: surfaceId, patches, edgeById };
}

/** 取坡面参数域：优先用 `solveRoofSurface` 挂载的 domain；手工构造的 plane 现场补建。 */
export function roofDomainOf(plane: RoofPlane): SurfaceDomain {
  return plane.domain ?? makeDomain(plane);
}

/** 由屋面曲面展开平面视图（下游屋脊线 / 檐口线 / 构造层消费）。 */
export function surfaceToRoofPlanes(surface: RoofSurface): RoofPlane[] {
  return surface.patches.map((p) => p.plane);
}

/**
 * 兼容入口：矩形 + 屋面规格 → 坡面平面列表（内部即 `solveRoofSurface` 的 patch 平面投影）。
 * 举折分段优先取 `spec.segmentation`（米制断点），否则取 `spec.curvatureSegments`（归一化 t）。
 */
export function buildRoofPlanes(rect: Rect2, spec: RoofSpec, eaveY: number, slopeRatio: number): RoofPlane[] {
  return surfaceToRoofPlanes(solveRoofSurface(rect, spec, eaveY, slopeRatio, spec.kind));
}

/** 坡面内第 tFrac 处的水平宽度（梯形/三角面线性插值；tFrac 允许 > 1：沿坡延长面）。 */
export function planeWidthAt(plane: RoofPlane, tFrac: number): number {
  return plane.eaveWidth + (plane.ridgeWidth - plane.eaveWidth) * tFrac;
}

/** 坡面檐→脊的水平单位向量（平面内由檐线中点指向脊线中点）。 */
export function planeUpslopeOf(plane: RoofPlane): Vec2 {
  if (plane.domain) return plane.domain.upslopeAt(0.5);
  const eaveMid = lerp(plane.eaveStart, plane.eaveEnd, 0.5);
  const ridgeMid = lerp(plane.ridgeStart, plane.ridgeEnd, 0.5);
  const du = ridgeMid.u - eaveMid.u;
  const dv = ridgeMid.v - eaveMid.v;
  const len = Math.hypot(du, dv);
  if (len > EPS) return { u: du / len, v: dv / len };
  const eaveDir = { u: plane.eaveEnd.u - plane.eaveStart.u, v: plane.eaveEnd.v - plane.eaveStart.v };
  const eaveLen = Math.hypot(eaveDir.u, eaveDir.v);
  if (eaveLen <= EPS) return { u: 0, v: 1 };
  return { u: -eaveDir.v / eaveLen, v: eaveDir.u / eaveLen };
}
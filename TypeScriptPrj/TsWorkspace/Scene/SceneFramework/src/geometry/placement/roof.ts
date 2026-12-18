/**
 * 几何内核 · 屋盖平面求解（算法 C，P3 基础通用算法）。
 *
 * 先由轮廓 + 屋面类型生成**坡面拓扑**（每个坡面是檐线到脊线的平面四边形/三角面），
 * 再在坡面局部 (s 沿檐, t 沿坡) 坐标里二维铺板，最后给出覆盖率与闭合诊断。
 * 不再依赖"每跨一块板 + AABB 反推坡度"。
 *
 * 纯函数、零 THREE、零随机。
 */

import type { PieceMetric } from './metric.js';
import { rectCenter, rectU1, rectV1, type Rect2 } from './rect.js';
import { tile2D, tileSpan, type Interval, type TileMode, type TilePolicy } from './tile.js';
import type { PlacementFrame, Vec2 } from './frame.js';

const EPS = 1e-9;

export type RoofKind = 'flat' | 'gable' | 'hip' | 'pyramid' | 'shed';

/** 举折分段：t 为坡面相对位置（0 = 檐口，1 = 脊线），段内坡板俯仰取 pitchBand。 */
export interface RoofCurvatureSegment {
  readonly t: number;
  readonly pitchBand: readonly [number, number];
}

export interface RoofSpec {
  readonly kind: RoofKind;
  /** 挑檐外扩（米），默认 0。 */
  readonly overhang?: number;
  /** 双坡屋脊轴向；缺省沿长边。 */
  readonly ridgeAxis?: 'u' | 'v';
  /** 坡面剖线：直线坡 / 举折（多段折线坡，按 curvatureSegments 切段）。 */
  readonly curvature?: 'none' | 'juzhe';
  /** 举折分段表（t 升序；首段从 0 起，末段必须到 1）。 */
  readonly curvatureSegments?: readonly RoofCurvatureSegment[];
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
}

export interface RoofPanelNode extends PlacementFrame {
  readonly planeId: string;
  readonly course: number;
  readonly scaleS: number;
  readonly scaleT: number;
  readonly tFrac: number;
}

export interface RoofIssue {
  readonly code: 'empty-panel' | 'eave-gap' | 'plane-coverage-short' | 'unsupported-kind';
  readonly message: string;
  readonly planeId?: string;
}

export interface RoofPlanResult {
  readonly planes: readonly RoofPlane[];
  readonly panels: readonly RoofPanelNode[];
  /** 坡面面积覆盖率（0–1，多坡面取最差）。 */
  readonly coverage: number;
  readonly courseMode: TileMode;
  readonly issues: readonly RoofIssue[];
}

/** 从件度量取坡板几何：宽（沿檐）与坡长。非坡板返回 undefined。 */
export function roofPanelGeometry(panel: PieceMetric): { readonly width: number; readonly slopeLen: number } | undefined {
  if (!panel.roof || panel.roof.flat) return undefined;
  const width = panel.span.u;
  const slopeLen = Math.hypot(panel.roof.run, panel.roof.rise);
  if (width <= EPS || slopeLen <= EPS) return undefined;
  return { width, slopeLen };
}

function dist(a: Vec2, b: Vec2): number {
  return Math.hypot(b.u - a.u, b.v - a.v);
}

function makePlane(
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

/** 举折：把每条坡面按 curvatureSegments 的 t 边界切成若干子坡面；端点连续、末段脊口 = 原 ridgeY。 */
function splitByCurvature(planes: readonly RoofPlane[], segments: readonly RoofCurvatureSegment[]): RoofPlane[] {
  const sorted = [...segments].sort((a, b) => a.t - b.t);
  // 每段 { t, pitchBand }：t = 该段起点（首段从 0 起），末段到 1。
  const bounds: number[] = [...sorted.map((s) => s.t), 1];
  const out: RoofPlane[] = [];
  for (const plane of planes) {
    for (let k = 0; k < sorted.length; k += 1) {
      const t0 = bounds[k]!;
      const t1 = bounds[k + 1]!;
      if (t1 - t0 <= EPS) continue;
      const e0 = lerp(plane.eaveStart, plane.ridgeStart, t0);
      const e1 = lerp(plane.eaveEnd, plane.ridgeEnd, t0);
      const r0 = lerp(plane.eaveStart, plane.ridgeStart, t1);
      const r1 = lerp(plane.eaveEnd, plane.ridgeEnd, t1);
      const segEaveY = plane.eaveY + plane.rise * t0;
      const run = plane.run * (t1 - t0);
      const riseRatio = plane.run <= EPS ? 0 : plane.rise / plane.run;
      const band = sorted[k]!.pitchBand;
      const seg = makePlane(`${plane.id}#seg${k}`, plane.kind, e0, e1, r0, r1, segEaveY, run, riseRatio);
      out.push({
        ...seg,
        // 几何抬升保持原轮廓连续（Σrise 不变）；pitch 写段俯仰带中点，作配板目标口径。
        pitch: (band[0] + band[1]) / 2,
        pitchBand: band,
        tRange: [t0, t1],
        segment: k,
      });
    }
  }
  return out;
}

/** 屋面拓扑图（算法 47/48/49）：矩形轮廓 + 屋面类型 → 坡面列表。 */
function buildBasePlanes(rect: Rect2, spec: RoofSpec, eaveY: number, slopeRatio: number): RoofPlane[] {
  const oh = Math.max(0, spec.overhang ?? 0);
  const u0 = rect.u0 - oh;
  const v0 = rect.v0 - oh;
  const u1 = rectU1(rect) + oh;
  const v1 = rectV1(rect) + oh;
  const L = u1 - u0;
  const D = v1 - v0;
  const c = rectCenter(rect);
  const planes: RoofPlane[] = [];

  switch (spec.kind) {
    case 'flat':
      return planes;
    case 'gable': {
      const axis = spec.ridgeAxis ?? (L >= D ? 'u' : 'v');
      if (axis === 'u') {
        const run = D / 2;
        planes.push(
          makePlane('front', 'quad', { u: u0, v: v0 }, { u: u1, v: v0 }, { u: u0, v: c.v }, { u: u1, v: c.v }, eaveY, run, slopeRatio),
          makePlane('back', 'quad', { u: u1, v: v1 }, { u: u0, v: v1 }, { u: u1, v: c.v }, { u: u0, v: c.v }, eaveY, run, slopeRatio),
        );
      } else {
        const run = L / 2;
        planes.push(
          makePlane('left', 'quad', { u: u0, v: v1 }, { u: u0, v: v0 }, { u: c.u, v: v1 }, { u: c.u, v: v0 }, eaveY, run, slopeRatio),
          makePlane('right', 'quad', { u: u1, v: v0 }, { u: u1, v: v1 }, { u: c.u, v: v0 }, { u: c.u, v: v1 }, eaveY, run, slopeRatio),
        );
      }
      return planes;
    }
    case 'hip': {
      const axis = spec.ridgeAxis ?? (L >= D ? 'u' : 'v');
      if (axis === 'u') {
        const run = D / 2;
        const ridgeHalf = Math.max(0, L / 2 - run);
        const r0 = { u: Math.max(u0 + run, c.u - ridgeHalf), v: c.v };
        const r1 = { u: Math.min(u1 - run, c.u + ridgeHalf), v: c.v };
        planes.push(
          makePlane('front', 'quad', { u: u0, v: v0 }, { u: u1, v: v0 }, { u: r0.u, v: r0.v }, { u: r1.u, v: r1.v }, eaveY, run, slopeRatio),
          makePlane('back', 'quad', { u: u1, v: v1 }, { u: u0, v: v1 }, { u: r1.u, v: r1.v }, { u: r0.u, v: r0.v }, eaveY, run, slopeRatio),
          makePlane('left', 'triangle', { u: u0, v: v1 }, { u: u0, v: v0 }, r0, r0, eaveY, run, slopeRatio),
          makePlane('right', 'triangle', { u: u1, v: v0 }, { u: u1, v: v1 }, r1, r1, eaveY, run, slopeRatio),
        );
      } else {
        const run = L / 2;
        const ridgeHalf = Math.max(0, D / 2 - run);
        const r0 = { u: c.u, v: Math.max(v0 + run, c.v - ridgeHalf) };
        const r1 = { u: c.u, v: Math.min(v1 - run, c.v + ridgeHalf) };
        planes.push(
          makePlane('left', 'quad', { u: u0, v: v1 }, { u: u0, v: v0 }, { u: r0.u, v: r0.v }, { u: r1.u, v: r1.v }, eaveY, run, slopeRatio),
          makePlane('right', 'quad', { u: u1, v: v0 }, { u: u1, v: v1 }, { u: r1.u, v: r1.v }, { u: r0.u, v: r0.v }, eaveY, run, slopeRatio),
          makePlane('front', 'triangle', { u: u0, v: v0 }, { u: u1, v: v0 }, r0, r0, eaveY, run, slopeRatio),
          makePlane('back', 'triangle', { u: u1, v: v1 }, { u: u0, v: v1 }, r1, r1, eaveY, run, slopeRatio),
        );
      }
      return planes;
    }
    case 'pyramid': {
      const run = Math.min(L, D) / 2;
      const apex = { u: c.u, v: c.v };
      planes.push(
        makePlane('front', 'triangle', { u: u0, v: v0 }, { u: u1, v: v0 }, apex, apex, eaveY, run, slopeRatio),
        makePlane('back', 'triangle', { u: u1, v: v1 }, { u: u0, v: v1 }, apex, apex, eaveY, run, slopeRatio),
        makePlane('left', 'triangle', { u: u0, v: v1 }, { u: u0, v: v0 }, apex, apex, eaveY, run, slopeRatio),
        makePlane('right', 'triangle', { u: u1, v: v0 }, { u: u1, v: v1 }, apex, apex, eaveY, run, slopeRatio),
      );
      return planes;
    }
    case 'shed': {
      planes.push(
        makePlane('main', 'quad', { u: u0, v: v0 }, { u: u1, v: v0 }, { u: u0, v: v1 }, { u: u1, v: v1 }, eaveY, D, slopeRatio),
      );
      return planes;
    }
  }
}

/** 屋面拓扑图：直线坡直接出平面列表；举折按分段表切子坡面。 */
export function buildRoofPlanes(rect: Rect2, spec: RoofSpec, eaveY: number, slopeRatio: number): RoofPlane[] {
  const base = buildBasePlanes(rect, spec, eaveY, slopeRatio);
  if (spec.curvature === 'juzhe' && spec.curvatureSegments && spec.curvatureSegments.length > 0) {
    return splitByCurvature(base, spec.curvatureSegments);
  }
  return base;
}

function lerp(a: Vec2, b: Vec2, t: number): Vec2 {
  return { u: a.u + (b.u - a.u) * t, v: a.v + (b.v - a.v) * t };
}

/** 坡面内第 tFrac 处的水平宽度（梯形/三角面线性插值）。 */
export function planeWidthAt(plane: RoofPlane, tFrac: number): number {
  return plane.eaveWidth + (plane.ridgeWidth - plane.eaveWidth) * tFrac;
}

export interface CoursePlan {
  readonly count: number;
  /** 各道中心沿坡距离（从檐口起算）。 */
  readonly centers: readonly number[];
  readonly scales: readonly number[];
  readonly mode: TileMode;
  readonly gaps: readonly Interval[];
}

/** 沿坡分道（算法 51）：按板坡长精确铺满坡面斜长。 */
export function partitionRoofCourses(plane: RoofPlane, panelSlopeLen: number, policy: TilePolicy = {}): CoursePlan {
  const res = tileSpan(plane.slopeLen, panelSlopeLen, policy);
  return { count: res.count, centers: res.centers, scales: res.scales, mode: res.mode, gaps: res.gaps };
}

/**
 * 坡面铺板（算法 52）：逐道按该道实际宽度沿檐铺排，映射到坡面坐标并合成 yaw+pitch。
 * `frames.includePitch=false` 时只给檐向 yaw（预倾斜件自带坡面几何时使用）。
 */
export function placeRoofPanels(
  plane: RoofPlane,
  panelW: number,
  panelSlopeLen: number,
  policy: TilePolicy = {},
  includePitch = true,
): { readonly nodes: readonly RoofPanelNode[]; readonly coverage: number; readonly issues: readonly RoofIssue[] } {
  const nodes: RoofPanelNode[] = [];
  const issues: RoofIssue[] = [];
  if (panelW <= EPS || panelSlopeLen <= EPS) {
    issues.push({ code: 'empty-panel', message: `坡面 ${plane.id} 的板度量非正`, planeId: plane.id });
    return { nodes, coverage: 0, issues };
  }
  const courses = partitionRoofCourses(plane, panelSlopeLen, policy);
  if (courses.count === 0) {
    issues.push({ code: 'empty-panel', message: `坡面 ${plane.id} 无法分道`, planeId: plane.id });
    return { nodes, coverage: 0, issues };
  }
  const eaveDir = { u: plane.eaveEnd.u - plane.eaveStart.u, v: plane.eaveEnd.v - plane.eaveStart.v };
  const eaveYaw = Math.atan2(-eaveDir.v, eaveDir.u);
  let usable = 0;
  let total = 0;
  for (let k = 0; k < courses.count; k += 1) {
    const tDist = courses.centers[k]!;
    const tFrac = Math.min(1, Math.max(0, tDist / Math.max(EPS, plane.slopeLen)));
    const width = planeWidthAt(plane, tFrac);
    const along = tileSpan(width, panelW, policy);
    total += 1;
    let coveredWidth = along.count * panelW * (along.scales[0] ?? 1);
    if (along.mode === 'gap' || along.mode === 'overhang') {
      coveredWidth = Math.min(width, coveredWidth);
      issues.push({
        code: 'plane-coverage-short',
        message: `坡面 ${plane.id} 第 ${k} 道沿檐覆盖不足（${coveredWidth.toFixed(2)}/${width.toFixed(2)} m）`,
        planeId: plane.id,
      });
    } else {
      usable += 1;
    }
    for (let i = 0; i < along.count; i += 1) {
      const sDist = along.centers[i]!;
      const f = width <= EPS ? 0 : sDist / width;
      const eavePt = lerp(plane.eaveStart, plane.eaveEnd, f);
      const ridgePt = lerp(plane.ridgeStart, plane.ridgeEnd, f);
      const p = lerp(eavePt, ridgePt, tFrac);
      const frame: PlacementFrame = includePitch
        ? { u: p.u, v: p.v, y: plane.eaveY + plane.rise * tFrac, yaw: eaveYaw, pitch: plane.pitch }
        : { u: p.u, v: p.v, y: plane.eaveY + plane.rise * tFrac, yaw: eaveYaw };
      nodes.push({ ...frame, planeId: plane.id, course: k, scaleS: along.scales[i]!, scaleT: courses.scales[k]!, tFrac });
    }
  }
  return { nodes, coverage: total === 0 ? 0 : usable / total, issues };
}

/** 屋盖平面总求解：buildRoofPlanes → placeRoofPanels → 闭合诊断（算法 46/57）。 */
export function solveRoofOnRect(
  rect: Rect2,
  spec: RoofSpec,
  eaveY: number,
  panel: PieceMetric,
  options: { readonly policy?: TilePolicy; readonly includePitch?: boolean; readonly wallTopY?: number; readonly eaveTolerance?: number } = {},
): RoofPlanResult {
  const policy = options.policy ?? {};
  const issues: RoofIssue[] = [];

  if (spec.kind === 'flat') {
    const alongU = tileSpan(rect.w, panel.span.u, policy);
    const alongV = tileSpan(rect.d, panel.span.v, policy);
    const nodes = tile2D(rect, panel.span.u, panel.span.v, policy);
    if (alongU.count === 0 || alongV.count === 0) {
      issues.push({ code: 'empty-panel', message: '平屋面板铺排为空' });
      return { planes: [], panels: [], coverage: 0, courseMode: 'empty', issues };
    }
    const coverU = Math.min(1, (alongU.count * panel.span.u * (alongU.scales[0] ?? 1)) / Math.max(EPS, rect.w));
    const coverV = Math.min(1, (alongV.count * panel.span.v * (alongV.scales[0] ?? 1)) / Math.max(EPS, rect.d));
    const coverage = coverU * coverV;
    if (coverage < 0.999) {
      issues.push({
        code: 'plane-coverage-short',
        message: `平屋面覆盖不足（U ${(coverU * 100).toFixed(1)}% × V ${(coverV * 100).toFixed(1)}% = ${(coverage * 100).toFixed(1)}%）`,
        planeId: 'flat',
      });
    }
    return {
      planes: [],
      panels: nodes.map((n) => ({ u: n.u, v: n.v, y: eaveY, yaw: 0, planeId: 'flat', course: 0, scaleS: n.scaleU, scaleT: n.scaleV, tFrac: 0 })),
      coverage,
      courseMode: alongU.mode === alongV.mode ? alongU.mode : 'gap',
      issues,
    };
  }

  const geom = roofPanelGeometry(panel);
  if (!geom) {
    return { planes: [], panels: [], coverage: 0, courseMode: 'empty', issues: [{ code: 'unsupported-kind', message: '缺少可用的坡板度量（需 pitch/roofRun 标注）' }] };
  }
  const slopeRatio = panel.roof!.rise / Math.max(EPS, panel.roof!.run);
  const planes = buildRoofPlanes(rect, spec, eaveY, slopeRatio);
  const panels: RoofPanelNode[] = [];
  let coverage = 1;
  let courseMode: TileMode = 'exact';
  for (const plane of planes) {
    const placed = placeRoofPanels(plane, geom.width, geom.slopeLen, policy, options.includePitch ?? true);
    panels.push(...placed.nodes);
    coverage = Math.min(coverage, placed.coverage);
    issues.push(...placed.issues);
    const courses = partitionRoofCourses(plane, geom.slopeLen, policy);
    if (courseMode === 'exact') courseMode = courses.mode;
    const worstAlong = tileSpan(plane.eaveWidth, geom.width, policy).mode;
    if (worstAlong === 'gap' || worstAlong === 'overhang') coverage = Math.min(coverage, 0.999);
  }
  const tol = options.eaveTolerance ?? 0.06;
  if (options.wallTopY !== undefined && Math.abs(eaveY - options.wallTopY) > tol) {
    issues.push({ code: 'eave-gap', message: `檐口 ${eaveY.toFixed(2)} 与墙顶 ${options.wallTopY.toFixed(2)} 脱开` });
  }
  return { planes, panels, coverage, courseMode, issues };
}
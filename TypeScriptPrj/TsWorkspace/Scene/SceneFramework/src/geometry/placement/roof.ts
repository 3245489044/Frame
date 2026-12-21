/**
 * 几何内核 · 屋盖平面求解（算法 C，P3 基础通用算法）。
 *
 * 先由轮廓 + 屋面类型生成**坡面拓扑**（每个坡面是檐线到脊线的平面四边形/三角面），
 * 再在坡面局部 (s 沿檐, t 沿坡) 坐标里铺板，最后给出覆盖率与闭合诊断。
 *
 * 坡板落位只认件度量里的实测坡板契约（`PieceMetric.roof`）：
 * - 分道按**水平进深 run**（道数 = ceil(坡面 run / 板 run)）；
 * - 统一 `panelFrameOnPlane`：件檐口底边中点落到坡面 (s, runStart)，y 取坡面在檐底边处高度；
 *   件上坡方向（slopeAxis + upDir）对齐坡面檐→脊方向；
 * - 预倾斜件只做残差俯仰补偿（|Δpitch| ≤ ROOF_PITCH_TOL），超差报 pitch-mismatch；
 * - 举折逐段按 `tan(mid(pitchBand))` 起坡，段端点按累计 rise 衔接。
 *
 * 纯函数、零 THREE、零随机。
 */

import type { PieceMetric, PieceRoofMetric } from './metric.js';
import { rectCenter, rectU1, rectV1, type Rect2 } from './rect.js';
import { tile2D, tileSpan, type Interval, type TileMode, type TilePolicy } from './tile.js';
import type { PlacementFrame, Vec2 } from './frame.js';
import { CONTACT_DEFAULTS, lapRise } from './contact.js';

const EPS = 1e-9;

/** 坡板实测坡角与坡面坡角允许的最大偏差（弧度）。 */
export const ROOF_PITCH_TOL = 0.04;

/** 坡板表面贴合判定阈值（米 / 无量纲 / 弧度）。 */
export const ROOF_SURFACE_FIT = Object.freeze({
  /** 檐口底边中点到坡面的竖直容差（米）。 */
  eaveDetach: 0.02,
  /** 板脊边（拟合坡面）越出屋脊线的容差（米）。 */
  ridgePierce: 0.05,
  /** 坡向点积下限。 */
  headingDot: 0.999,
  /** 有效坡角与坡面坡角差容差（弧度）。 */
  pitchDelta: 0.04,
});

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
  /** 该道中心在坡面上的相对位置（0 = 檐口，1 = 脊线）。 */
  readonly tFrac: number;
  /** 该道檐底边起点沿坡水平距离（米，从檐口起算）。 */
  readonly runStart: number;
  /** 该道沿坡面法向的抬升量（米，= 道号 × lapLift；已换算进 `y`；缺省 0）。 */
  readonly lift?: number;
}

export interface RoofIssue {
  readonly code: 'empty-panel' | 'eave-gap' | 'plane-coverage-short' | 'unsupported-kind' | 'pitch-mismatch';
  readonly message: string;
  readonly planeId?: string;
}

export interface RoofPlanResult {
  readonly planes: readonly RoofPlane[];
  readonly panels: readonly RoofPanelNode[];
  /** 坡面覆盖率（0–1，多坡面取最差）。 */
  readonly coverage: number;
  readonly courseMode: TileMode;
  readonly issues: readonly RoofIssue[];
}

/** 坡板几何摘要（全部来自实测契约，不再有半坡兜底）。 */
export interface RoofPanelGeometry {
  /** 沿檐宽（米）。 */
  readonly width: number;
  /** 全坡水平投影进深（米）。 */
  readonly run: number;
  /** 全坡竖直抬升（米）。 */
  readonly rise: number;
  /** 坡面斜长（米）。 */
  readonly slopeLen: number;
  /** 坡角（弧度）。 */
  readonly pitch: number;
}

/** 从件度量取坡板几何；非坡板返回 undefined。 */
export function roofPanelGeometry(panel: PieceMetric): RoofPanelGeometry | undefined {
  if (!panel.roof || panel.roof.flat) return undefined;
  const roof = panel.roof;
  if (roof.run <= EPS || roof.rise <= EPS || roof.spanU <= EPS) return undefined;
  return {
    width: roof.spanU,
    run: roof.run,
    rise: roof.rise,
    slopeLen: Math.hypot(roof.run, roof.rise),
    pitch: roof.pitch,
  };
}

function dist(a: Vec2, b: Vec2): number {
  return Math.hypot(b.u - a.u, b.v - a.v);
}

function lerp(a: Vec2, b: Vec2, t: number): Vec2 {
  return { u: a.u + (b.u - a.u) * t, v: a.v + (b.v - a.v) * t };
}

function clamp01(value: number): number {
  return Math.min(1, Math.max(0, value));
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

/**
 * 举折：把每条坡面按 curvatureSegments 的 t 边界切成若干子坡面。
 * 每段坡角 = 该段 pitchBand 中点（几何真源），抬升 rise_k = run_k · tan(mid)；
 * 段端点按累计 rise 衔接（seg[k+1].eaveY = seg[k].ridgeY），不再沿用单一斜率直线切段。
 */
function splitByCurvature(planes: readonly RoofPlane[], segments: readonly RoofCurvatureSegment[]): RoofPlane[] {
  const sorted = [...segments].sort((a, b) => a.t - b.t);
  const bounds: number[] = [...sorted.map((s) => s.t), 1];
  const out: RoofPlane[] = [];
  for (const plane of planes) {
    let runningY = plane.eaveY;
    for (let k = 0; k < sorted.length; k += 1) {
      const t0 = bounds[k]!;
      const t1 = bounds[k + 1]!;
      if (t1 - t0 <= EPS) continue;
      const e0 = lerp(plane.eaveStart, plane.ridgeStart, t0);
      const e1 = lerp(plane.eaveEnd, plane.ridgeEnd, t0);
      const r0 = lerp(plane.eaveStart, plane.ridgeStart, t1);
      const r1 = lerp(plane.eaveEnd, plane.ridgeEnd, t1);
      const run = plane.run * (t1 - t0);
      const band = sorted[k]!.pitchBand;
      const segPitch = Math.max(0, (band[0] + band[1]) / 2);
      const riseRatio = Math.tan(segPitch);
      const seg = makePlane(`${plane.id}#seg${k}`, plane.kind, e0, e1, r0, r1, runningY, run, riseRatio);
      out.push({
        ...seg,
        pitchBand: band,
        tRange: [t0, t1],
        segment: k,
      });
      runningY = seg.ridgeY;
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

/** 坡面内第 tFrac 处的水平宽度（梯形/三角面线性插值）。 */
export function planeWidthAt(plane: RoofPlane, tFrac: number): number {
  return plane.eaveWidth + (plane.ridgeWidth - plane.eaveWidth) * tFrac;
}

/** 坡面檐→脊的水平单位向量（平面内由檐线中点指向脊线中点）。 */
export function planeUpslopeOf(plane: RoofPlane): Vec2 {
  const eaveMid = lerp(plane.eaveStart, plane.eaveEnd, 0.5);
  const ridgeMid = lerp(plane.ridgeStart, plane.ridgeEnd, 0.5);
  const du = ridgeMid.u - eaveMid.u;
  const dv = ridgeMid.v - eaveMid.v;
  const len = Math.hypot(du, dv);
  if (len > EPS) return { u: du / len, v: dv / len };
  const eaveDir = { u: plane.eaveEnd.u - plane.eaveStart.u, v: plane.eaveEnd.v - plane.eaveStart.v };
  const eaveLen = Math.hypot(eaveDir.u, eaveDir.v);
  if (eaveLen <= EPS) return { u: 0, v: 1 };
  // 退化坡面：檐向逆时针 90°。
  return { u: -eaveDir.v / eaveLen, v: eaveDir.u / eaveLen };
}

/** 件局部「上坡方向」向量（水平面内）。 */
function pieceLocalUp(roof: PieceRoofMetric): Vec2 {
  if (roof.slopeAxis === 'v') return { u: 0, v: roof.upDir };
  return { u: roof.upDir, v: 0 };
}

/**
 * 件局部偏移 vec 按 YXZ 旋转（先绕局部 X 俯仰，再绕 Y 偏航）后的世界偏移。
 * 与组件渲染口径一致：rotation.order='YXZ'，rotation.y=yaw，rotation.x=pitch。
 */
function rotateLocal(vec: readonly [number, number, number], yaw: number, pitch: number): [number, number, number] {
  const [x, y, z] = vec;
  const cp = Math.cos(pitch);
  const sp = Math.sin(pitch);
  const y1 = y * cp - z * sp;
  const z1 = y * sp + z * cp;
  const cy = Math.cos(yaw);
  const sy = Math.sin(yaw);
  return [x * cy + z1 * sy, y1, -x * sy + z1 * cy];
}

export interface PanelFrameResult {
  readonly frame: PlacementFrame;
  /** 件实测坡角与坡面坡角之差（预倾斜件；`piece.pitch - plane.pitch`）。 */
  readonly pitchDelta: number;
  /** 是否满足坡角匹配容差（预倾斜件必须 ≤ ROOF_PITCH_TOL）。 */
  readonly pitchOk: boolean;
}

/**
 * 坡板落位核心 `panelFrameOnPlane`：锚点 / 朝向 / 坡度三件事一次算清。
 *
 * - 朝向：件局部上坡方向（slopeAxis + upDir）对齐坡面檐→脊水平方向；
 * - 锚点：件契约的「檐口底边中点」落到坡面 (f 沿檐, runStart 沿坡水平) 处，
 *   y 取坡面在该处的高度（`eaveY + rise · runStart / run`），再反推件原点位置；
 * - 坡度：预倾斜件按 `piece.pitch` 落位，残差 `upDir · (bakedPitch − plane.pitch)` 给 frame.pitch 补偿；
 *   非预倾斜件 bakedPitch = 0，旋转到坡面坡角。
 *
 * @param plane 坡面
 * @param roof 件实测坡板契约
 * @param f 沿檐相对位置（0 = eaveStart，1 = eaveEnd，按该道檐线宽度归一）
 * @param runStart 该道檐底边起点沿坡水平距离（米，从檐口起算）
 */
export function panelFrameOnPlane(plane: RoofPlane, roof: PieceRoofMetric, f: number, runStart: number): PanelFrameResult {
  const eavePt = lerp(plane.eaveStart, plane.eaveEnd, f);
  const ridgePt = lerp(plane.ridgeStart, plane.ridgeEnd, f);
  const t = clamp01(runStart / Math.max(EPS, plane.run));
  const base = lerp(eavePt, ridgePt, t);
  const ySurf = plane.eaveY + plane.rise * t;

  const upHat = planeUpslopeOf(plane);
  const upYaw = Math.atan2(-upHat.v, upHat.u);
  const localUp = pieceLocalUp(roof);
  const localUpYaw = Math.atan2(-localUp.v, localUp.u);
  const yaw = upYaw - localUpYaw;

  const pitchDelta = roof.preSlanted ? roof.pitch - plane.pitch : 0;
  const pitchOk = !roof.preSlanted || Math.abs(pitchDelta) <= ROOF_PITCH_TOL + 1e-9;
  const bakedPitch = roof.preSlanted ? roof.pitch : 0;
  const residual = roof.upDir * (bakedPitch - plane.pitch);

  const anchor = rotateLocal(roof.anchor.eavePoint, yaw, residual);
  const frame: PlacementFrame = {
    u: base.u - anchor[0],
    v: base.v - anchor[2],
    y: ySurf - anchor[1],
    yaw,
    ...(Math.abs(residual) > 1e-4 ? { pitch: residual } : {}),
  };
  return { frame, pitchDelta, pitchOk };
}

/** 坡面板表面贴合复核结果（纯几何反算；全部来自帧 + 件契约）。 */
export interface RoofPanelSurfaceFit {
  /** 板檐底边中点相对坡面的竖直偏差（米，有符号）。 */
  readonly eaveDetach: number;
  /** 板脊边（契约 ridgePoint）高出屋脊线的量（米，有符号）。 */
  readonly ridgePierce: number;
  /** 件上坡方向（水平面）与坡面檐→脊方向的点积。 */
  readonly headingDot: number;
  /** 件有效坡角与坡面坡角之差（弧度，非负）。 */
  readonly pitchDelta: number;
  /** 檐底边落在坡面上的水平进深位置（米）。 */
  readonly runStart: number;
  readonly ok: boolean;
}

/** 用求解输出帧 + 件契约反算表面贴合判定（P3 闭合门禁的唯一几何口径）。 */
export function panelSurfaceFit(plane: RoofPlane, roof: PieceRoofMetric, frame: PlacementFrame): RoofPanelSurfaceFit {
  const yaw = frame.yaw;
  const pitch = frame.pitch ?? 0;
  const eaveOff = rotateLocal(roof.anchor.eavePoint, yaw, pitch);
  const ridgeOff = rotateLocal(roof.anchor.ridgePoint, yaw, pitch);
  const eavePos = { u: frame.u + eaveOff[0], v: frame.v + eaveOff[2], y: frame.y + eaveOff[1] };
  const ridgePos = { u: frame.u + ridgeOff[0], v: frame.v + ridgeOff[2], y: frame.y + ridgeOff[1] };

  const eaveMid = lerp(plane.eaveStart, plane.eaveEnd, 0.5);
  const upHat = planeUpslopeOf(plane);
  const along = (eavePos.u - eaveMid.u) * upHat.u + (eavePos.v - eaveMid.v) * upHat.v;
  const tRaw = along / Math.max(EPS, plane.run);
  const surfaceY = plane.eaveY + plane.rise * tRaw;
  const eaveDetach = eavePos.y - surfaceY;

  const du = ridgePos.u - eavePos.u;
  const dv = ridgePos.v - eavePos.v;
  const horiz = Math.hypot(du, dv);
  const headingDot = horiz > EPS ? (du * upHat.u + dv * upHat.v) / horiz : 0;
  const effectivePitch = Math.atan2(ridgePos.y - eavePos.y, Math.max(EPS, horiz));
  const pitchDelta = Math.abs(effectivePitch - plane.pitch);
  // 脊边按坡面沿坡延长面复核（overhang 单道时板脊边允许越过脊线落到延长坡面上，不算浮高穿脊）。
  const ridgeAlong = ((ridgePos.u - eaveMid.u) * upHat.u + (ridgePos.v - eaveMid.v) * upHat.v) / Math.max(EPS, plane.run);
  const ridgeSurfaceY = plane.eaveY + plane.rise * ridgeAlong;
  const ridgePierce = ridgePos.y - ridgeSurfaceY;

  const ok = Math.abs(eaveDetach) <= ROOF_SURFACE_FIT.eaveDetach + 1e-9
    && ridgePierce <= ROOF_SURFACE_FIT.ridgePierce + 1e-9
    && headingDot >= ROOF_SURFACE_FIT.headingDot - 1e-9
    && pitchDelta <= ROOF_SURFACE_FIT.pitchDelta + 1e-9;
  return { eaveDetach, ridgePierce, headingDot, pitchDelta, runStart: tRaw * plane.run, ok };
}

export interface CoursePlan {
  readonly count: number;
  /** 各道檐底边起点沿坡水平距离（米，从檐口起算，单调不减）。 */
  readonly starts: readonly number[];
  /** 各道中心沿坡水平距离（米，从檐口起算）。 */
  readonly centers: readonly number[];
  readonly scales: readonly number[];
  readonly mode: TileMode;
  readonly gaps: readonly Interval[];
  /** 各道沿坡面法线的抬升量（米）：`lifts[k] = k · lapLift`，第 0 道不抬。 */
  readonly lifts: readonly number[];
  /** `scales` 是否存在非 1 值（出口需消费缩放）；当前分道恒为 1 → false。 */
  readonly requiresFit: boolean;
}

/**
 * 沿坡分道（算法 51）：按**水平进深 run** 分道。
 * 道数 = ceil(坡面 run / 板 run)；相邻道起点等距错开，末道脊边正好落到坡面脊线：
 * `step = (plane.run − panelRun) / (count − 1)`，搭接量 `panelRun − step ∈ [0, panelRun)`。
 */
export function partitionRoofCourses(plane: RoofPlane, panelRun: number, policy: TilePolicy = {}): CoursePlan {
  if (!(plane.run > EPS) || !(panelRun > EPS)) {
    return { count: 0, starts: [], centers: [], scales: [], mode: 'empty', gaps: [], lifts: [], requiresFit: false };
  }
  const lapLift = Math.max(0, policy.lapLiftMeters ?? CONTACT_DEFAULTS.lapLiftMeters);
  const count = Math.max(1, Math.ceil(plane.run / panelRun - 1e-6));
  const starts: number[] = [];
  if (count === 1) {
    starts.push(0);
  } else {
    const step = (plane.run - panelRun) / (count - 1);
    for (let k = 0; k < count; k += 1) {
      starts.push(Math.min(plane.run, Math.max(0, k * step)));
    }
  }
  const centers = starts.map((s) => Math.min(plane.run, s + panelRun / 2));
  const mode: TileMode = plane.run < panelRun - 1e-6
    ? 'overhang'
    : Math.abs(plane.run - count * panelRun) <= 1e-6
      ? 'exact'
      : 'overlap';
  // 搭接道（k ≥ 1）沿坡面法线逐道抬升：搭接带立体错层，板面不再共面（Z3）。
  const lifts = starts.map((_, k) => (k === 0 ? 0 : k * lapLift));
  return { count, starts, centers, scales: new Array<number>(count).fill(1), mode, gaps: [], lifts, requiresFit: false };
}

/**
 * 坡面铺板（算法 52）：逐道按该道檐线实际宽度沿檐铺排，统一经 `panelFrameOnPlane` 锚定。
 * 预倾斜件坡角与坡面偏差超 `ROOF_PITCH_TOL` 时整面报 `pitch-mismatch`（由选件层换件）。
 */
export function placeRoofPanels(
  plane: RoofPlane,
  panel: PieceMetric,
  policy: TilePolicy = {},
): { readonly nodes: readonly RoofPanelNode[]; readonly coverage: number; readonly issues: readonly RoofIssue[] } {
  const nodes: RoofPanelNode[] = [];
  const issues: RoofIssue[] = [];
  const roof = panel.roof;
  if (!roof || roof.flat) {
    issues.push({ code: 'empty-panel', message: `坡面 ${plane.id} 的件 ${panel.id} 无坡板契约`, planeId: plane.id });
    return { nodes, coverage: 0, issues };
  }
  const geom = roofPanelGeometry(panel);
  if (!geom) {
    issues.push({ code: 'empty-panel', message: `坡面 ${plane.id} 的板度量非正`, planeId: plane.id });
    return { nodes, coverage: 0, issues };
  }
  if (roof.preSlanted && Math.abs(roof.pitch - plane.pitch) > ROOF_PITCH_TOL + 1e-9) {
    issues.push({
      code: 'pitch-mismatch',
      message: `坡面 ${plane.id} 坡角 ${plane.pitch.toFixed(3)} rad 与坡板 ${panel.id} 实测坡角 ${roof.pitch.toFixed(3)} rad 相差 ${(roof.pitch - plane.pitch).toFixed(3)}，超过容差 ${ROOF_PITCH_TOL}`,
      planeId: plane.id,
    });
    return { nodes, coverage: 0, issues };
  }
  const courses = partitionRoofCourses(plane, geom.run, policy);
  if (courses.count === 0) {
    issues.push({ code: 'empty-panel', message: `坡面 ${plane.id} 无法分道`, planeId: plane.id });
    return { nodes, coverage: 0, issues };
  }
  let usable = 0;
  let total = 0;
  for (let k = 0; k < courses.count; k += 1) {
    const runStart = courses.starts[k]!;
    const width = planeWidthAt(plane, clamp01(runStart / Math.max(EPS, plane.run)));
    const along = tileSpan(width, geom.width, policy);
    total += 1;
    let coveredWidth = along.count * geom.width * (along.scales[0] ?? 1);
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
    const tFrac = clamp01((runStart + geom.run / 2) / Math.max(EPS, plane.run));
    // 搭接道沿坡面法向抬升：竖直分量 = lift / cos(pitch)，只改 y，不改 yaw/坡角。
    const lift = courses.lifts[k] ?? 0;
    const liftY = lift > 0 ? lapRise(lift, plane.pitch) : 0;
    for (let i = 0; i < along.count; i += 1) {
      const sDist = along.centers[i]!;
      const f = width <= EPS ? 0 : sDist / width;
      const placed = panelFrameOnPlane(plane, roof, f, runStart);
      nodes.push({
        ...placed.frame,
        y: placed.frame.y + liftY,
        planeId: plane.id,
        course: k,
        scaleS: along.scales[i]!,
        scaleT: courses.scales[k]!,
        tFrac,
        runStart,
        ...(lift > 0 ? { lift } : {}),
      });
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
  options: { readonly policy?: TilePolicy; readonly wallTopY?: number; readonly eaveTolerance?: number } = {},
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
      panels: nodes.map((n) => ({
        u: n.u,
        v: n.v,
        y: eaveY,
        yaw: 0,
        planeId: 'flat',
        course: 0,
        scaleS: n.scaleU,
        scaleT: n.scaleV,
        tFrac: 0,
        runStart: 0,
      })),
      coverage,
      courseMode: alongU.mode === alongV.mode ? alongU.mode : 'gap',
      issues,
    };
  }

  const geom = roofPanelGeometry(panel);
  if (!geom) {
    return {
      planes: [],
      panels: [],
      coverage: 0,
      courseMode: 'empty',
      issues: [{ code: 'unsupported-kind', message: '缺少可用的坡板实测契约（slope 未登记或非坡板）' }],
    };
  }
  const slopeRatio = geom.rise / Math.max(EPS, geom.run);
  const planes = buildRoofPlanes(rect, spec, eaveY, slopeRatio);
  const panels: RoofPanelNode[] = [];
  let coverage = 1;
  let courseMode: TileMode = 'exact';
  for (const plane of planes) {
    const placed = placeRoofPanels(plane, panel, policy);
    panels.push(...placed.nodes);
    coverage = Math.min(coverage, placed.coverage);
    issues.push(...placed.issues);
    const courses = partitionRoofCourses(plane, geom.run, policy);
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
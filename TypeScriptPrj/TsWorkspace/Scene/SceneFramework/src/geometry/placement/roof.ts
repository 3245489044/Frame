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
import type { Rect2 } from './rect.js';
import { tile2D, tileSpan, type Interval, type TileMode, type TilePolicy } from './tile.js';
import type { PlacementFrame, Vec2 } from './frame.js';
import { CONTACT_DEFAULTS, lapRise } from './contact.js';
import {
  buildRoofPlanes,
  planeUpslopeOf,
  planeWidthAt,
  type RoofPlane,
  type RoofSpec,
} from './roofSurface.js';
import { planRoofCourses, type RoofTilePolicy } from './roofTiling.js';

export { buildRoofPlanes, planeUpslopeOf, planeWidthAt, roofDomainOf, solveRoofSurface, surfaceToRoofPlanes } from './roofSurface.js';
export type { RoofCurvatureSegment, RoofKind, RoofPlane, RoofPatch, RoofRunSegmentation, RoofSpec, RoofSurface, RoofSurfaceEdge, SurfaceDomain } from './roofSurface.js';
export { planRoofCourses, ROOF_TILE_DEFAULTS } from './roofTiling.js';
export type { RoofCourseMode, RoofCoursePlan, RoofCourseReason, RoofCourseSpan, RoofTilePolicy } from './roofTiling.js';
export { evaluateCourseInvariants, evaluatePanelInvariants, evaluateSeamShared, ROOF_GATE_TOLERANCE } from './roofGate.js';
export type { CourseInvariantOptions, CourseLayoutIssue, PanelInvariantCheck, PanelInvariantCode, PanelInvariantIssue, PanelInvariantOptions } from './roofGate.js';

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
  /**
   * 顶段裁切（trim）后的沿坡保留比例（0 < 1；缺省 = 1 不裁）。
   * 裁切沿脊端：渲染层按该比例在件局部坡轴方向裁掉脊侧几何（保持坡角与瓦垄节距，不缩放）。
   */
  readonly trimmed?: number;
}

export interface RoofIssue {
  readonly code:
    | 'empty-panel'
    | 'eave-gap'
    | 'plane-coverage-short'
    | 'unsupported-kind'
    | 'pitch-mismatch'
    | 'ridge-crossing'
    | 'segment-crossing'
    | 'degenerate-course'
    | 'course-layout'
    | 'trim-exceeds';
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
  const t = runStart / Math.max(EPS, plane.run);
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

/** 坡面铺板策略：沿檐铺排沿用 `TilePolicy`，沿坡分道叠加 `RoofTilePolicy`。 */
export type RoofPanelPlacementPolicy = TilePolicy & RoofTilePolicy & {
  /** 本段板覆盖进深（米，缺省 = 坡面 run）：举折中段可 = 折线进深 + 搭接量（板压入下一段折点之下）。 */
  readonly coverageRun?: number;
};

/** 旧 `partitionRoofCourses` 出口：道序口径（列表 + 抬升 + 模式），由 `planRoofCourses` 求解。 */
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

const EMPTY_COURSE_PLAN: CoursePlan = { count: 0, starts: [], centers: [], scales: [], mode: 'empty', gaps: [], lifts: [], requiresFit: false };

/**
 * 沿坡分道（兼容出口）：委托 `planRoofCourses`（I1 域内 / I2 首末贴边 / I3 无退化步距）。
 * 无合法解（板比域宽且未允许裁切 / 步距退化）时返回 `count = 0`，不再有 `overhang` 静默放行。
 */
export function partitionRoofCourses(plane: RoofPlane, panelRun: number, policy: TilePolicy & RoofTilePolicy = {}): CoursePlan {
  const plan = planRoofCourses(plane.run, panelRun, policy);
  if (!plan.valid || plan.count === 0) return EMPTY_COURSE_PLAN;
  const mode: TileMode = plan.mode === 'exact' ? 'exact' : plan.mode === 'trim' ? 'exact' : 'overlap';
  return {
    count: plan.count,
    starts: plan.starts,
    centers: plan.centers,
    scales: new Array<number>(plan.count).fill(1),
    mode,
    gaps: [],
    lifts: plan.lifts,
    requiresFit: false,
  };
}

/**
 * 坡面铺板（算法 52）：沿坡按 `planRoofCourses` 分道，逐道按该道檐线实际宽度沿檐铺排，统一经 `panelFrameOnPlane` 锚定。
 * - 预倾斜件坡角与坡面偏差超 `ROOF_PITCH_TOL` 时整面报 `pitch-mismatch`；
 * - 分道非法（越脊 / 退化步距 / 裁切超限）时不再铺板，按原因报 `ridge-crossing / degenerate-course / trim-exceeds`；
 * - 顶段裁切（`allowTrim`）时末道节点带 `trimmed = 域 run / 板 run`（沿坡保留比例）；
 * - `coverageRun` 可大于坡面 run（举折中段板压入下一段折点之下的搭接带）。
 */
export function placeRoofPanels(
  plane: RoofPlane,
  panel: PieceMetric,
  policy: RoofPanelPlacementPolicy = {},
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
  const coverageRun = policy.coverageRun ?? plane.run;
  const courses = planRoofCourses(coverageRun, geom.run, policy);
  if (!courses.valid || courses.count === 0) {
    const code = courses.reason === 'ridge-crossing' ? 'ridge-crossing'
      : courses.reason === 'degenerate-step' ? 'degenerate-course'
        : courses.reason === 'trim-exceeds' ? 'trim-exceeds'
          : 'empty-panel';
    issues.push({ code, message: `坡面 ${plane.id}：${courses.message ?? '无法分道'}`, planeId: plane.id });
    return { nodes, coverage: 0, issues };
  }
  let usable = 0;
  let total = 0;
  for (let k = 0; k < courses.count; k += 1) {
    const span = courses.spans[k]!;
    const runStart = span.r0;
    const width = Math.max(0, planeWidthAt(plane, runStart / Math.max(EPS, plane.run)));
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
    const tFrac = clamp01((span.r1) / Math.max(EPS, coverageRun));
    // 搭接道沿坡面法向抬升：竖直分量 = lift / cos(pitch)，只改 y，不改 yaw/坡角。
    const lift = courses.lifts[k] ?? 0;
    const liftY = lift > 0 ? lapRise(lift, plane.pitch) : 0;
    const trimmed = span.trimmed ? (span.r1 - span.r0) / Math.max(EPS, geom.run) : undefined;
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
        scaleT: 1,
        tFrac,
        runStart,
        ...(lift > 0 ? { lift } : {}),
        ...(trimmed !== undefined && trimmed < 1 - 1e-9 ? { trimmed } : {}),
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
  options: { readonly policy?: RoofPanelPlacementPolicy; readonly wallTopY?: number; readonly eaveTolerance?: number } = {},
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
    const courses = partitionRoofCourses(plane, geom.run, { allowTrim: true, ...policy });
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
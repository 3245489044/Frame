/**
 * 几何内核 · 屋面不变量门禁（RoofInvariantGate，屋面通用基础框架 P0）。
 *
 * 只做**反算**：输入 patch（坡面平面 + 参数域）、件实测坡板契约、落位帧，输出越界 / 脱开 / 朝向读数。
 * 纪律：本文件不 import 任何求解函数（不调 `planRoofCourses` / `panelFrameOnPlane` / `placeRoofPanels`），
 * 与求解器共用同一错误模型的门禁会自证健康——这里必须能独立把求解器判红。
 *
 * 不变量（与方案 §4.2 对齐）：
 * - I1 域内：板有效脊边沿坡位置 r1 ≤ 域 run + 允许量；对屋脊面越界记 `ridge-crossing`，对举折中段记 `segment-crossing`；
 *   允许量：屋脊面 = 0.02 m 容差（顶段裁切后按保留比例折算）；举折中段 = min(lapMax, 0.30 × run)（折点搭接带）。
 * - I2/I3 道序：`evaluateCourseInvariants` 只读 (r0, 板 run, 域 run)，核对首道贴檐 / 末道贴脊（或顶段裁切 ≤ trimMax）/
 *   步距 ≥ max(minStepAbs, minStepRatio·panelRun) / 搭接 ≤ maxLapRatio·panelRun。
 * - I5 法线朝外：板有效法线世界 up 分量 ≥ 0.5。
 * - 贴面 / 坡向 / 坡角沿用 `ROOF_GATE_TOLERANCE` 口径（eaveDetach / headingDot / pitchDelta）。
 *
 * 纯函数、零 THREE、零随机。
 */

import type { PieceRoofMetric } from './metric.js';
import type { PlacementFrame } from './frame.js';
import { roofDomainOf, type RoofPlane } from './roofSurface.js';
import { ROOF_TILE_DEFAULTS } from './roofTiling.js';

const EPS = 1e-9;

/** 门禁容差（独立常量；不引用求解器内部阈值）。 */
export const ROOF_GATE_TOLERANCE = Object.freeze({
  /** 板有效脊边越界容差（米）。 */
  overshoot: 0.02,
  /** 板檐底中点相对坡面竖直偏差容差（米）。 */
  eaveDetach: 0.02,
  /** 坡向点积下限。 */
  headingDot: 0.999,
  /** 有效坡角与坡面坡角差容差（弧度）。 */
  pitchDelta: 0.04,
  /** 板有效法线世界 up 分量下限。 */
  faceDot: 0.5,
});

export type PanelInvariantCode =
  | 'ridge-crossing'
  | 'segment-crossing'
  | 'surface-detach'
  | 'heading-mismatch'
  | 'face-inward'
  | 'pitch-mismatch';

export interface PanelInvariantOptions {
  /**
   * 板沿坡方向保留比例（0 < keep ≤ 1，缺省 1）。
   * 顶段裁切（trim）时 = 域 run / 板 run → 有效脊边按此折算（裁掉的是脊端）。
   */
  readonly keepRatio?: number;
  /** 该坡面的脊边是否为屋脊（true → 越界记 ridge-crossing；false → 举折中段，允许折点搭接带）。 */
  readonly ridgeIsMainRidge?: boolean;
  /** 举折中段折点搭接带允许上限（米，缺省 min(lapMax, 0.30 × 域 run)）。 */
  readonly lapAllowance?: number;
  /** 搭接道沿坡面法线的设计抬升量（米；= 节点 `lift`）。板檐底贴合判定扣除该抬升：竖直分量 = lift / cos(pitch)。 */
  readonly liftMeters?: number;
  readonly tol?: number;
}

export interface PanelInvariantIssue {
  readonly code: PanelInvariantCode;
  readonly message: string;
}

export interface PanelInvariantCheck {
  /** 檐底边中点沿坡位置（米，檐口 = 0）。 */
  readonly r0: number;
  /** 有效脊边沿坡位置（米；trim 时按 keepRatio 折算）。 */
  readonly r1: number;
  /** 有效脊边超出域 run 的量（米，有符号；> 0 即越界）。 */
  readonly overshoot: number;
  /** 本面允许的折点搭接量（米；屋脊面 = 0）。 */
  readonly lapAllowance: number;
  readonly eaveDetach: number;
  readonly headingDot: number;
  readonly faceDot: number;
  readonly pitchDelta: number;
  readonly issues: readonly PanelInvariantIssue[];
}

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

/**
 * 单块坡板的不变量反算（独立于求解器实现）。
 * 只消费：坡面参数域（domain）+ 件实测坡度契约（run / pitch / anchor / upDir / preSlanted）+ 落位帧。
 */
export function evaluatePanelInvariants(
  plane: RoofPlane,
  roof: PieceRoofMetric,
  frame: PlacementFrame,
  options: PanelInvariantOptions = {},
): PanelInvariantCheck {
  const domain = roofDomainOf(plane);
  const run = domain.run;
  const tol = options.tol ?? ROOF_GATE_TOLERANCE.overshoot;
  const ridgeIsMainRidge = options.ridgeIsMainRidge !== false;
  const lapAllowance = ridgeIsMainRidge
    ? 0
    : Math.max(0, options.lapAllowance ?? Math.min(ROOF_TILE_DEFAULTS.lapMax, ROOF_TILE_DEFAULTS.lapMaxRatio * run));
  const yaw = frame.yaw;
  const pitch = frame.pitch ?? 0;

  const eaveOff = rotateLocal(roof.anchor.eavePoint, yaw, pitch);
  const ridgeOff = rotateLocal(roof.anchor.ridgePoint, yaw, pitch);
  const eavePos = { u: frame.u + eaveOff[0], v: frame.v + eaveOff[2], y: frame.y + eaveOff[1] };
  const ridgePos = { u: frame.u + ridgeOff[0], v: frame.v + ridgeOff[2], y: frame.y + ridgeOff[1] };

  const eParam = domain.paramOf(eavePos.u, eavePos.v);
  const rParam = domain.paramOf(ridgePos.u, ridgePos.v);
  const keepRatio = Math.min(1, Math.max(0, options.keepRatio ?? 1));
  const r0 = eParam.r;
  const r1 = eParam.r + (rParam.r - eParam.r) * keepRatio;
  const overshoot = r1 - run;

  const issues: PanelInvariantIssue[] = [];
  if (overshoot > lapAllowance + tol + EPS) {
    const over = overshoot - lapAllowance;
    issues.push({
      code: ridgeIsMainRidge ? 'ridge-crossing' : 'segment-crossing',
      message: `${ridgeIsMainRidge ? '板脊边越出屋脊线' : '板脊边越过段界'} ${over.toFixed(3)} m（r1=${r1.toFixed(3)}，域 run=${run.toFixed(3)}，允许=${lapAllowance.toFixed(3)}）`,
    });
  }

  const surfaceY = domain.pointAt(eParam.s, eParam.r).y;
  const liftVert = (options.liftMeters ?? 0) / Math.max(0.1, Math.cos(domain.pitch));
  const eaveDetach = eavePos.y - liftVert - surfaceY;
  if (Math.abs(eaveDetach) > ROOF_GATE_TOLERANCE.eaveDetach + 1e-9) {
    issues.push({
      code: 'surface-detach',
      message: `板檐底脱离坡面 ${eaveDetach.toFixed(3)} m（容差 ±${ROOF_GATE_TOLERANCE.eaveDetach}）`,
    });
  }

  const upHat = domain.upslopeAt(eParam.s);
  const du = ridgePos.u - eavePos.u;
  const dv = ridgePos.v - eavePos.v;
  const horiz = Math.hypot(du, dv);
  const headingDot = horiz > EPS ? (du * upHat.u + dv * upHat.v) / horiz : 0;
  if (headingDot < ROOF_GATE_TOLERANCE.headingDot - 1e-9) {
    issues.push({
      code: 'heading-mismatch',
      message: `板坡向点积 ${headingDot.toFixed(3)} < ${ROOF_GATE_TOLERANCE.headingDot}（板摆反 / 斜摆）`,
    });
  }

  const effectivePitch = Math.atan2(ridgePos.y - liftVert - eavePos.y, Math.max(EPS, horiz));
  const pitchDelta = Math.abs(effectivePitch - domain.pitch);
  if (pitchDelta > ROOF_GATE_TOLERANCE.pitchDelta + 1e-9) {
    issues.push({
      code: 'pitch-mismatch',
      message: `板有效坡角 ${effectivePitch.toFixed(3)} rad 与坡面 ${domain.pitch.toFixed(3)} rad 相差 ${pitchDelta.toFixed(3)} > ${ROOF_GATE_TOLERANCE.pitchDelta}`,
    });
  }

  // I5 法线朝外：板有效法线（件局部坡面法线经 YXZ 旋转）世界 up 分量。
  const baked = roof.preSlanted ? roof.pitch : 0;
  const localNormal: [number, number, number] = roof.preSlanted
    ? [0, Math.cos(baked), roof.upDir < 0 ? Math.sin(baked) : -Math.sin(baked)]
    : [0, 1, 0];
  const worldNormal = rotateLocal(localNormal, yaw, pitch);
  const faceDot = worldNormal[1];
  if (faceDot < ROOF_GATE_TOLERANCE.faceDot - 1e-9) {
    issues.push({
      code: 'face-inward',
      message: `板有效法线朝下（up 分量 ${faceDot.toFixed(3)} < ${ROOF_GATE_TOLERANCE.faceDot}）`,
    });
  }

  return { r0, r1, overshoot, lapAllowance, eaveDetach, headingDot, faceDot, pitchDelta, issues };
}

export interface CourseLayoutIssue {
  readonly code: 'degenerate-course' | 'course-layout';
  readonly message: string;
}

export interface CourseInvariantOptions {
  /** 末道是否为顶段裁切（裁切边 = 脊线）。 */
  readonly trimmedLast?: boolean;
  /** 末道允许超出域 run 的量（米；举折中段 = lapMax，屋脊面 = 0）。 */
  readonly endOvershootMax?: number;
  readonly minStepAbs?: number;
  readonly minStepRatio?: number;
  readonly maxLapRatio?: number;
  readonly trimMax?: number;
  readonly tol?: number;
}

/**
 * 道序布局不变量（I2/I3 独立反算）：只看每道的檐底起点 r0 与板 run，不调用分道求解器。
 * - 首道 r0 ≈ 0；
 * - 相邻道步距 ≥ max(minStepAbs, minStepRatio × panelRun)（无退化双影道）且 ≤ panelRun（不露缝）；
 * - 相邻道搭接 ≤ maxLapRatio × panelRun；
 * - 末道覆盖终点：不欠铺（≥ run − tol）；未裁切时越界 ≤ endOvershootMax + tol；裁切时裁量 ∈ (0, trimMax·panelRun]。
 */
export function evaluateCourseInvariants(
  run: number,
  panelRun: number,
  starts: readonly number[],
  options: CourseInvariantOptions = {},
): readonly CourseLayoutIssue[] {
  const issues: CourseLayoutIssue[] = [];
  if (starts.length === 0) return issues;
  const tol = options.tol ?? 0.02;
  const minStep = Math.max(options.minStepAbs ?? ROOF_TILE_DEFAULTS.minStepAbs, (options.minStepRatio ?? ROOF_TILE_DEFAULTS.minStepRatio) * panelRun);
  const maxLap = (options.maxLapRatio ?? ROOF_TILE_DEFAULTS.maxLapRatio) * panelRun;
  const trimMax = options.trimMax ?? ROOF_TILE_DEFAULTS.trimMax;
  const sorted = [...starts].sort((a, b) => a - b);
  if (Math.abs(sorted[0]!) > tol) {
    issues.push({ code: 'course-layout', message: `首道檐底起点 ${sorted[0]!.toFixed(3)} ≠ 0` });
  }
  for (let k = 1; k < sorted.length; k += 1) {
    const step = sorted[k]! - sorted[k - 1]!;
    if (step < minStep - 1e-6) {
      issues.push({
        code: 'degenerate-course',
        message: `第 ${k} 道与前道步距 ${step.toFixed(3)} m < 下限 ${minStep.toFixed(3)} m（退化双影叠板）`,
      });
    }
    if (step > panelRun + 1e-6) {
      issues.push({ code: 'course-layout', message: `第 ${k} 道步距 ${step.toFixed(3)} > 板 run ${panelRun.toFixed(3)}（露缝）` });
    } else if (panelRun - step > maxLap + 1e-6) {
      issues.push({ code: 'course-layout', message: `第 ${k} 道搭接 ${(panelRun - step).toFixed(3)} m > 上限 ${maxLap.toFixed(3)} m` });
    }
  }
  const last = sorted.length - 1;
  const rawEnd = sorted[last]! + panelRun;
  if (options.trimmedLast) {
    const trim = rawEnd - run;
    if (trim < -tol) {
      issues.push({ code: 'course-layout', message: `末道裁切后仍欠铺 ${(-trim).toFixed(3)} m（域 run ${run.toFixed(3)}，板端 ${rawEnd.toFixed(3)}）` });
    } else if (trim > trimMax * panelRun + tol) {
      issues.push({ code: 'course-layout', message: `末道裁切量 ${trim.toFixed(3)} m 超过上限 ${(trimMax * panelRun).toFixed(3)} m` });
    }
  } else {
    const allowed = Math.max(0, options.endOvershootMax ?? 0);
    if (rawEnd < run - tol) {
      issues.push({ code: 'course-layout', message: `末道脊边 ${rawEnd.toFixed(3)} 欠铺域 run ${run.toFixed(3)}（短 ${(run - rawEnd).toFixed(3)} m）` });
    } else if (rawEnd > run + allowed + tol) {
      issues.push({ code: 'course-layout', message: `末道脊边 ${rawEnd.toFixed(3)} 越出域 run ${run.toFixed(3)} 达 ${(rawEnd - run).toFixed(3)} m（允许 ${allowed.toFixed(3)} m）` });
    }
  }
  return issues;
}

/** I4 段界共享：相邻段的共享边必须是同一对象（或缺省时坐标差 ≤ tol）。 */
export function evaluateSeamShared(
  a: { readonly start: { readonly u: number; readonly v: number }; readonly end: { readonly u: number; readonly v: number }; readonly id?: string },
  b: { readonly start: { readonly u: number; readonly v: number }; readonly end: { readonly u: number; readonly v: number }; readonly id?: string },
  tol = 0.005,
): boolean {
  const near = (p: { u: number; v: number }, q: { u: number; v: number }): boolean => Math.hypot(p.u - q.u, p.v - q.v) <= tol;
  return (near(a.start, b.start) && near(a.end, b.end)) || (near(a.start, b.end) && near(a.end, b.start));
}
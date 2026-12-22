/**
 * 几何内核 · 屋面分道求解（RoofTiling，屋面通用基础框架 P2）。
 *
 * 取代旧 `ceil(run / panelRun)` + `step = (run − panelRun)/(count − 1)` 的退化公式：
 * - **I2 首末贴边**：首道 r0 = 0；末道 r1 必须恰好落在坡面脊线 r = run（不越、不欠）；
 * - **I1 域内**：每道覆盖 [r0, r1] ⊆ [0, run]；不提供"越界 overhang 合法"分支，
 *   板比域宽时只有两种合法出路：`trim`（顶段裁切，须显式允许）或返回 `ridge-crossing` 让选件/分段层换件；
 * - **I3 无退化道**：相邻道步距 `step ≥ max(minStepAbs, minStepRatio × panelRun)`（缺省 0.25 m / 25% 板 run），
 *   杜绝"run 比板 run 大 3 cm 就被分成两道 98% 重叠双影板"；
 * - 多道时按等距搭接铺排：`step = (run − panelRun) / (n − 1)`，要求 `step ≤ panelRun − minLap`；
 *   从最小可行 n 起试，取第一个满足步距下限的解（步距随 n 增大而减小，故只需找到最小的合法 n）。
 *
 * 纯函数、零 THREE、零随机。
 */

const EPS = 1e-9;

export type RoofCourseMode = 'empty' | 'exact' | 'lap' | 'trim';
export type RoofCourseReason = 'empty' | 'ridge-crossing' | 'degenerate-step' | 'trim-exceeds';

export interface RoofTilePolicy {
  /** 是否允许"顶段裁切"（板 run 比域 run 宽时裁到域长，裁量比例 ≤ trimMax）。缺省 false。 */
  readonly allowTrim?: boolean;
  /** 单道最小步距（米），缺省 0.25。 */
  readonly minStepAbs?: number;
  /** 单道最小步距 / 板 run 比例，缺省 0.25。 */
  readonly minStepRatio?: number;
  /** 相邻道最大搭接比例（lap / panelRun），缺省 0.6。 */
  readonly maxLapRatio?: number;
  /** 顶段裁切最大比例（裁掉量 / 板 run），缺省 0.35。 */
  readonly trimMax?: number;
  /** 搭接道沿坡面法线抬升（米），缺省沿用 contact 默认 0.02。 */
  readonly lapLiftMeters?: number;
  /** 檐道垫层抬升（米，沿坡面法线；全部道次统一叠加在 `k·lapLift` 之上），缺省 0.02。 */
  readonly seatLiftMeters?: number;
  /** 数值容差（米），缺省 1e-6。 */
  readonly tol?: number;
}

export interface RoofCourseSpan {
  readonly course: number;
  /** 本道檐底边沿坡起点（米，从檐口起算）。 */
  readonly r0: number;
  /** 本道有效覆盖终点（米）；trim 时 = 域 run，否则 = r0 + panelRun。 */
  readonly r1: number;
  readonly trimmed: boolean;
}

export interface RoofCoursePlan {
  readonly valid: boolean;
  readonly reason?: RoofCourseReason;
  readonly message?: string;
  readonly count: number;
  readonly spans: readonly RoofCourseSpan[];
  readonly starts: readonly number[];
  readonly centers: readonly number[];
  readonly lifts: readonly number[];
  readonly mode: RoofCourseMode;
  /** 采用的步距（单道 = panelRun）。 */
  readonly step: number;
  /** 采用的单道最小步距下限（= max(minStepAbs, minStepRatio × panelRun)）。 */
  readonly minStep: number;
  /** 采用的搭接量（panelRun − step，单道 = 0）。 */
  readonly lap: number;
  /** trim 模式下裁掉的比例（裁掉量 / panelRun；非 trim 为 0）。 */
  readonly trimRatio: number;
}

/** 分道策略缺省值（分道求解器与独立门禁共用的策略常量真源）。 */
export const ROOF_TILE_DEFAULTS = Object.freeze({
  minStepAbs: 0.25,
  minStepRatio: 0.25,
  maxLapRatio: 0.6,
  trimMax: 0.35,
  lapMax: 0.3,
  lapMaxRatio: 0.3,
  lapLiftMeters: 0.02,
  seatLiftMeters: 0.001,
});

const DEFAULT_MIN_STEP_ABS = ROOF_TILE_DEFAULTS.minStepAbs;
const DEFAULT_MIN_STEP_RATIO = 0.25;
const DEFAULT_MAX_LAP_RATIO = 0.6;
const DEFAULT_TRIM_MAX = 0.35;
const DEFAULT_LAP_LIFT = 0.02;
const DEFAULT_SEAT_LIFT = 0.001;
const DEFAULT_TOL = 1e-6;

function emptyPlan(reason: RoofCourseReason, message: string, minStep: number = DEFAULT_MIN_STEP_ABS): RoofCoursePlan {
  return {
    valid: false,
    reason,
    message,
    count: 0,
    spans: [],
    starts: [],
    centers: [],
    lifts: [],
    mode: 'empty',
    step: 0,
    minStep,
    lap: 0,
    trimRatio: 0,
  };
}

/**
 * 单坡面沿坡分道求解（I1/I2/I3 不变量内建）。
 *
 * @param run 本段坡面折线进深（米，从檐到本段脊/折点）
 * @param panelRun 坡板全坡水平投影进深（米，来自件实测契约）
 */
export function planRoofCourses(run: number, panelRun: number, policy: RoofTilePolicy = {}): RoofCoursePlan {
  const tol = policy.tol ?? DEFAULT_TOL;
  const minStepAbs = policy.minStepAbs ?? DEFAULT_MIN_STEP_ABS;
  const minStepRatio = policy.minStepRatio ?? DEFAULT_MIN_STEP_RATIO;
  const maxLapRatio = policy.maxLapRatio ?? DEFAULT_MAX_LAP_RATIO;
  const trimMax = policy.trimMax ?? DEFAULT_TRIM_MAX;
  const lapLift = Math.max(0, policy.lapLiftMeters ?? DEFAULT_LAP_LIFT);
  const seatLift = Math.max(0, policy.seatLiftMeters ?? DEFAULT_SEAT_LIFT);
  const minStep = Math.max(minStepAbs, minStepRatio * Math.max(0, panelRun));

  if (!(run > EPS) || !(panelRun > EPS)) {
    return emptyPlan('empty', `分道输入非正（run ${run}，板 run ${panelRun}）`, minStep);
  }

  const build = (spans: RoofCourseSpan[], mode: RoofCourseMode, step: number, trimRatio: number): RoofCoursePlan => {
    const starts = spans.map((s) => s.r0);
    // 檐道垫层抬升（seatLift）全道叠加：屋面铺板与檐口基准 eaveY 之间留一层垫层，
    // 避免第 0 道底面与压 eaveY 的檐口层底面落入同一平面（z-fight）；搭接道再逐道加 k·lapLift。
    const lifts = spans.map((_, k) => seatLift + k * lapLift);
    return {
      valid: true,
      count: spans.length,
      spans,
      starts,
      centers: spans.map((s) => (s.r0 + s.r1) / 2),
      lifts,
      mode,
      step,
      minStep,
      lap: Math.max(0, panelRun - step),
      trimRatio,
    };
  };

  // 单道：run ≤ 板 run。相等 = exact；run 更短 = 必须裁切（顶段裁切，显式允许且裁量 ≤ trimMax）。
  if (run <= panelRun + tol) {
    if (panelRun - run <= tol) {
      return build([{ course: 0, r0: 0, r1: run, trimmed: false }], 'exact', panelRun, 0);
    }
    const trimRatio = (panelRun - run) / panelRun;
    if (!policy.allowTrim) {
      return emptyPlan(
        'ridge-crossing',
        `坡面进深 ${run.toFixed(3)} m < 板 run ${panelRun.toFixed(3)} m：板脊边将越出脊线 ${(panelRun - run).toFixed(3)} m（未允许裁切）`,
        minStep,
      );
    }
    if (trimRatio > trimMax + tol) {
      return emptyPlan(
        'trim-exceeds',
        `坡面进深 ${run.toFixed(3)} m 对板 run ${panelRun.toFixed(3)} m：裁切比例 ${(trimRatio * 100).toFixed(1)}% 超过上限 ${(trimMax * 100).toFixed(0)}%`,
        minStep,
      );
    }
    return build([{ course: 0, r0: 0, r1: run, trimmed: true }], 'trim', panelRun, trimRatio);
  }

  // 多道：run > panelRun。n 从小往大试，取第一个可行解：
  //   (a) 整板等距搭接（不裁切）：step = (run − panelRun)/(n − 1) ∈ [stepMin, panelRun]；
  //   (b) 顶道裁切收边（tilePolicy.mode = 'trim'）：前 n−1 道等距 step，末道从 r0 铺到 run 后裁掉脊端，
  //       step ∈ [stepMin, stepMax]，末道保留长 L_last = run − (n−1)·step ∈ [panelRun·(1−trimMax), panelRun]（取裁量最小 → step 取下界）。
  // 步距下限 stepMin = max(minStepAbs, minStepRatio·panelRun, (1 − maxLapRatio)·panelRun)：同时守住 I3 无退化道与最大搭接。
  const stepMin = Math.max(minStep, (1 - maxLapRatio) * panelRun);
  const stepMax = panelRun;
  const maxCourses = Math.max(2, Math.ceil(run / Math.max(stepMin, EPS)) + 1);
  for (let n = 2; n <= maxCourses; n += 1) {
    const step = (run - panelRun) / (n - 1);
    if (step >= stepMin - tol && step <= stepMax + tol) {
      const spans: RoofCourseSpan[] = [];
      for (let k = 0; k < n; k += 1) {
        const r0 = k * step;
        spans.push({ course: k, r0, r1: Math.min(run, r0 + panelRun), trimmed: false });
      }
      spans[n - 1] = { course: n - 1, r0: (n - 1) * step, r1: run, trimmed: false };
      return build(spans, step >= panelRun - tol ? 'exact' : 'lap', step, 0);
    }
    if (!policy.allowTrim) continue;
    // 顶道裁切：step 取下界使末道保留最长（裁量最小）；校验 L_last ∈ [run·(1−trimMax), panelRun]。
    const lo = Math.max(stepMin, (run - panelRun) / (n - 1));
    const hi = Math.min(stepMax, (run - panelRun * (1 - trimMax)) / (n - 1));
    if (lo > hi + tol) continue;
    const chosenStep = lo;
    const r0Last = (n - 1) * chosenStep;
    const lastLen = run - r0Last;
    if (lastLen > panelRun + tol || lastLen < panelRun * (1 - trimMax) - tol) continue;
    const spans: RoofCourseSpan[] = [];
    for (let k = 0; k < n; k += 1) {
      const r0 = k * chosenStep;
      if (k === n - 1) spans.push({ course: k, r0, r1: run, trimmed: true });
      else spans.push({ course: k, r0, r1: Math.min(run, r0 + panelRun), trimmed: false });
    }
    return build(spans, 'trim', chosenStep, (panelRun - lastLen) / panelRun);
  }

  return emptyPlan(
    'degenerate-step',
    `坡面进深 ${run.toFixed(3)} m 对板 run ${panelRun.toFixed(3)} m：整板/搭接/裁切均无合法分道（要求步距 ∈ [${stepMin.toFixed(3)}, ${stepMax.toFixed(3)}] m，裁切 ≤ ${(trimMax * 100).toFixed(0)}%），需换件`,
    minStep,
  );
}
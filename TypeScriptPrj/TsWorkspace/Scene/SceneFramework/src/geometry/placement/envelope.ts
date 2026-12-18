/**
 * 落位包络（P2 框架纯函数）。
 *
 * 职责边界（对齐通用框架方案 §3.5）：
 * - 每件落位按件半占地收进 lot 矩形，锚点不直接压边；内缩后仍出圈才记 `inside=false`；
 * - 挑出容差（檐口/阳台）由调用方按阈值传入，包络判定与 `core/lotBounds` 同一套余量口径；
 * - 本模块只做坐标解算，不选件、不记账、不认包名。
 */

/** lot 局部矩形（中心原点，米）。 */
export interface EnvelopeLot {
  readonly w: number;
  readonly d: number;
}

/** 落位解算输入。 */
export interface EnvelopeInput {
  readonly lot: EnvelopeLot;
  /** 锚点 u（件心，局部坐标）。 */
  readonly u: number;
  /** 锚点 v（件心，局部坐标）。 */
  readonly v: number;
  /** 件半占地宽（米）。 */
  readonly halfW: number;
  /** 件半占地深（米）。 */
  readonly halfD: number;
}

/** 落位结果：内缩后的件心 + 是否收进包络。 */
export interface Placement {
  readonly u: number;
  readonly v: number;
  /** 件能否收进 lot 包络（件比 lot 大时为 false）。 */
  readonly inside: boolean;
  /** 锚点是否被包络内缩过。 */
  readonly clamped: boolean;
}

/**
 * 把锚点收进件半占地包络。
 *
 * 纯函数：同一输入恒出同一坐标，不读随机流、不访问件册。
 * 挑出件（檐口/阳台）允许越出 lot 的容差由策略层按宿主给定，不在本包络内放宽。
 */
export function placeInEnvelope(input: EnvelopeInput): Placement {
  const { lot, halfW, halfD } = input;

  const minU = -lot.w / 2 + halfW;
  const maxU = lot.w / 2 - halfW;
  const minV = -lot.d / 2 + halfD;
  const maxV = lot.d / 2 - halfD;

  // 件比 lot 还大：可用范围倒挂，退到中心，记收不进包络。
  if (minU > maxU || minV > maxV) {
    return { u: 0, v: 0, inside: false, clamped: true };
  }

  let clamped = false;
  const clampAxis = (value: number, lo: number, hi: number): number => {
    if (value < lo) {
      clamped = true;
      return lo;
    }
    if (value > hi) {
      clamped = true;
      return hi;
    }
    return value;
  };

  const u = clampAxis(input.u, minU, maxU);
  const v = clampAxis(input.v, minV, maxV);

  return { u, v, inside: true, clamped };
}

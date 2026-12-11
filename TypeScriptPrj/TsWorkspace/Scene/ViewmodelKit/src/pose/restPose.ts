/**
 * 基准（rest / ADS）位姿合成。
 *
 * 框架只持有"基准位姿槽位"与插值规则；具体枪械的腰射落点、ADS 落点、
 * group 偏航等业务数值由项目侧通过 RestPoseConfig 注入，框架不写死任何枪型。
 */

import { clamp, lerp } from 'scene-framework';
import type { ViewPoseInput, ViewPose, FeedbackDelta } from './types.js';
import { VIEW_POSE_FIELDS, writeViewPose } from './types.js';

/** 一把武器在视图空间的基准位姿槽位（米 / 弧度）。 */
export interface RestPoseConfig {
  /** 腰射基准：位移 + 欧拉旋转。 */
  readonly hip: ViewPose;
  /** ADS 基准：位移 + 欧拉旋转。 */
  readonly ads: ViewPose;
  /** 视图模型 group 的固定偏航（弧度），用于抵消模型朝向。 */
  readonly groupYaw: number;
  /** 冲刺姿态偏移（相对腰射基准的增量，米 / 弧度）。 */
  readonly sprintOffset: ViewPose;
}

/** 基准合成结果：base 为插值后的静态基准，group 偏航单独给出。字段可写。 */
export interface RestPoseResult {
  base: ViewPose;
  groupYaw: number;
}

/** 缺省冲刺偏移：零增量，项目侧按资产表覆盖。 */
export const ZERO_SPRINT_OFFSET: ViewPose = { x: 0, y: 0, z: 0, rx: 0, ry: 0, rz: 0 };

/**
 * 按 adsBlend 在 hip 与 ads 之间插值。
 * ADS 时瞄具补偿（sightHeight）抬升 y 轴，使瞄具光轴贴向视线；
 * 冲刺偏移叠在腰射基准上，ADS 期间收敛。
 * 这些补偿只作用于视图基准，不进入弹道方向。
 */
export function composeRestPose(input: ViewPoseInput, config: RestPoseConfig): RestPoseResult {
  const t = clamp(input.adsBlend, 0, 1);
  const sprintW = clamp(input.sprintBlend, 0, 1) * (1 - t);
  const base: ViewPose = { x: 0, y: 0, z: 0, rx: 0, ry: 0, rz: 0 };

  for (const field of VIEW_POSE_FIELDS) {
    base[field] = lerp(config.hip[field], config.ads[field], t) + config.sprintOffset[field] * sprintW;
  }

  // ADS 补偿：把瞄具光轴抬到视线高度；腰射时不施加。
  base.y += input.sightHeight * t;

  return { base, groupYaw: config.groupYaw };
}

/**
 * 把基准与各轨道差量合成为最终位姿（base + Σ delta）。
 * 旋转按小角度欧拉叠加；大角度动作请走骨骼/四元数，不要塞进这里。
 */
export function composeFinalPose(
  rest: RestPoseResult,
  tracks: { recoil: FeedbackDelta; sway: FeedbackDelta; bob: FeedbackDelta; impulse: FeedbackDelta },
  out: ViewPose,
): ViewPose {
  writeViewPose(out, rest.base);
  const deltas = [tracks.recoil, tracks.sway, tracks.bob, tracks.impulse];
  for (const field of VIEW_POSE_FIELDS) {
    let sum = 0;
    for (const delta of deltas) sum += delta[field];
    out[field] += sum;
  }
  return out;
}

/**
 * 反馈轨道抽象：每条轨道只产出本帧差量（位移 + 欧拉旋转）。
 *
 * 现有项目把后坐、摆动、步行摆、动作冲量混在一个位姿表达式里，
 * 新增反馈只能继续往同一表达式塞项。Track 把它们拆成可独立更新、
 * 可独立重置的轨道，合成器最后统一叠加。
 */

import type { FeedbackDelta } from '../pose/types.js';

/** 轨道本帧输入（由位姿合成器装配后传入）。 */
export interface TrackContext {
  readonly dt: number;
  /** 0..1 瞄准混合。 */
  readonly adsBlend: number;
  /** 0..1 移动系数。 */
  readonly moveBlend: number;
  readonly airborne: boolean;
  /** 视角角速度（弧度/秒），供滞后摆动使用。 */
  readonly angularVelocity: { x: number; y: number };
  /** 摆动重量系数（1 = 标准）。 */
  readonly swayWeight: number;
  /** 播放时间（秒），供步行摆/呼吸的相位使用。 */
  readonly time: number;
}

/** 一条可叠加的视图反馈轨道。 */
export interface Track {
  /** 本帧差量；轨道内部复用缓冲，不要长期持有引用。 */
  readonly delta: FeedbackDelta;
  /** 推进轨道状态；`swayTarget` 为可选的显式摆动目标。 */
  update(ctx: TrackContext, swayTarget?: { x: number; y: number }): FeedbackDelta;
  /** 清空状态与差量：切枪/重置时调用。 */
  reset(): void;
}

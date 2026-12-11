/**
 * 步行摆 + 呼吸起伏轨道：相位驱动的小幅往复位移/旋转。
 *
 * 步行幅度随 moveBlend 展开；ADS 时整体收敛；空中给一个悬空浮动。
 * 相位由外部 time 推进，轨道不持有时钟。
 */

import { clamp } from 'scene-framework';
import type { FeedbackDelta } from '../pose/types.js';
import type { Track, TrackContext } from './Track.js';

export interface BobOptions {
  /** 步行横向摆幅（米）。 */
  readonly strideX?: number;
  /** 步行垂直起伏（米）。 */
  readonly strideY?: number;
  /** 呼吸垂直起伏（米），静止时保留。 */
  readonly breathY?: number;
  /** 步行节奏（弧度/秒）。 */
  readonly strideRate?: number;
  /** ADS 收敛比例。 */
  readonly adsDamp?: number;
  /** 冲刺节奏（弧度/秒）。 */
  readonly sprintRate?: number;
  /** 横摆相对纵摆的比例。 */
  readonly sideRatio?: number;
}

export class BobTrack implements Track {
  readonly delta: FeedbackDelta = { x: 0, y: 0, z: 0, rx: 0, ry: 0, rz: 0 };

  private readonly strideX: number;
  private readonly strideY: number;
  private readonly breathY: number;
  private readonly strideRate: number;
  private readonly sprintRate: number;
  private readonly adsDamp: number;
  private readonly sideRatio: number;
  private phase = 0;

  constructor(options: BobOptions = {}) {
    this.strideX = options.strideX ?? 0.014;
    this.strideY = options.strideY ?? 0.01;
    this.breathY = options.breathY ?? 0.004;
    this.strideRate = options.strideRate ?? 7.5;
    this.sprintRate = options.sprintRate ?? 11.5;
    this.adsDamp = options.adsDamp ?? 0.8;
    this.sideRatio = options.sideRatio ?? 0.7;
  }

  update(ctx: TrackContext): FeedbackDelta {
    // 相位积分而不是 sin(绝对时间)：走/冲刺切换频率的瞬间相位不会跳变。
    const rate = this.strideRate + (this.sprintRate - this.strideRate) * clamp(ctx.moveBlend, 0, 1);
    this.phase += ctx.dt * rate;
    const phase = this.phase;
    const stride = Math.sin(phase);
    const strideUp = Math.sin(phase * 2);

    const moveOpen = clamp(ctx.moveBlend, 0, 1);
    const adsFade = 1 - ctx.adsBlend * this.adsDamp;

    const strideX = this.strideX * stride * this.sideRatio * moveOpen;
    const strideY = this.strideY * strideUp * moveOpen;
    const breathY = this.breathY * Math.sin(ctx.time * 1.7);

    this.delta.x = strideX * adsFade;
    this.delta.y = (strideY + breathY) * adsFade;
    this.delta.rz = strideX * 0.4 * adsFade;
    this.delta.z = 0;
    this.delta.rx = 0;
    this.delta.ry = 0;

    // 空中：给一个轻微浮动，避免模型钉死在原位。
    if (ctx.airborne) {
      this.delta.y += this.breathY * 0.8 * Math.sin(ctx.time * 2.3);
    }
    return this.delta;
  }

  reset(): void {
    this.phase = 0;
    this.delta.x = 0;
    this.delta.y = 0;
    this.delta.z = 0;
    this.delta.rx = 0;
    this.delta.ry = 0;
    this.delta.rz = 0;
  }
}

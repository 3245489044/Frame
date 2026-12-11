/**
 * 视角摆动轨道：模型相对视线做滞后跟随，体现"拿枪的惯性"。
 *
 * 输入是视角角速度；轨道用阻尼把角速度积分成位移/旋转差量，
 * ADS 与移动时按系数收敛。框架不规定鼠标灵敏度，只消费角速度。
 */

import { clamp, damp } from 'scene-framework';
import type { FeedbackDelta } from '../pose/types.js';
import type { Track, TrackContext } from './Track.js';

export interface SwayOptions {
  /** 水平/垂直滞后位移增益（米每弧度/秒）。 */
  readonly lateralGain?: number;
  readonly verticalGain?: number;
  /** 旋转滞后增益（弧度每弧度/秒）。 */
  readonly pitchGain?: number;
  readonly yawGain?: number;
  /** 趋近速率（每秒）。 */
  readonly lambda?: number;
}

export class SwayTrack implements Track {
  readonly delta: FeedbackDelta = { x: 0, y: 0, z: 0, rx: 0, ry: 0, rz: 0 };

  private readonly lateralGain: number;
  private readonly verticalGain: number;
  private readonly pitchGain: number;
  private readonly yawGain: number;
  private readonly lambda: number;

  private px = 0;
  private py = 0;
  private prx = 0;
  private pry = 0;

  constructor(options: SwayOptions = {}) {
    this.lateralGain = options.lateralGain ?? 0.012;
    this.verticalGain = options.verticalGain ?? 0.01;
    this.pitchGain = options.pitchGain ?? 0.02;
    this.yawGain = options.yawGain ?? 0.02;
    this.lambda = options.lambda ?? 9;
  }

  update(ctx: TrackContext, target?: { x: number; y: number }): FeedbackDelta {
    const weight = clamp(ctx.swayWeight, 0, Number.POSITIVE_INFINITY);
    // 显式目标值（项目已含重量/ADS 收敛）优先；否则由角速度反推滞后目标。
    const targetX = target?.x ?? -ctx.angularVelocity.y * this.lateralGain * weight;
    const targetY = target?.y ?? ctx.angularVelocity.x * this.verticalGain * weight;
    const targetRx = target?.y ?? -ctx.angularVelocity.x * this.pitchGain * weight;
    const targetRy = target?.x ?? -ctx.angularVelocity.y * this.yawGain * weight;

    this.px = damp(this.px, targetX, this.lambda, ctx.dt);
    this.py = damp(this.py, targetY, this.lambda, ctx.dt);
    this.prx = damp(this.prx, targetRx, this.lambda, ctx.dt);
    this.pry = damp(this.pry, targetRy, this.lambda, ctx.dt);

    // ADS 与静止时摆动收敛；移动/空中允许更大滞后。
    const adsFade = 1 - ctx.adsBlend * 0.8;
    const moveOpen = 0.6 + ctx.moveBlend * 0.4;
    const scale = clamp(adsFade * moveOpen, 0, 1);

    this.delta.x = this.px * scale;
    this.delta.y = this.py * scale;
    this.delta.rx = this.prx * scale;
    this.delta.ry = this.pry * scale;
    this.delta.z = 0;
    this.delta.rz = 0;
    return this.delta;
  }

  reset(): void {
    this.px = 0;
    this.py = 0;
    this.prx = 0;
    this.pry = 0;
    this.delta.x = 0;
    this.delta.y = 0;
    this.delta.z = 0;
    this.delta.rx = 0;
    this.delta.ry = 0;
    this.delta.rz = 0;
  }
}

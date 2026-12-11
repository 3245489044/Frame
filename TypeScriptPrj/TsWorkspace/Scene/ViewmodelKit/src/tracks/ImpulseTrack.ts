/**
 * 动作冲量轨道：落地、换弹、战术动作等一次性位移/旋转冲击。
 *
 * 冲量以弹簧速度注入，随后自然收敛；与后坐轨道分离，
 * 避免"受击/落地"与"连发上跳"共用一个弹簧状态互相覆盖。
 */

import { springStep, type SpringState } from 'scene-framework';
import type { FeedbackDelta } from '../pose/types.js';
import type { Track, TrackContext } from './Track.js';

export interface ImpulseOptions {
  readonly stiffness?: number;
  readonly damping?: number;
}

interface ImpulseChannel {
  readonly state: SpringState;
  readonly stiffness: number;
  readonly damping: number;
}

function makeChannel(stiffness: number, damping: number): ImpulseChannel {
  return { state: { value: 0, velocity: 0 }, stiffness, damping };
}

/** 六通道冲量：x/y/z 位移 + rx/ry/rz 欧拉旋转。 */
export type ImpulseVector = Partial<FeedbackDelta>;

export class ImpulseTrack implements Track {
  readonly delta: FeedbackDelta = { x: 0, y: 0, z: 0, rx: 0, ry: 0, rz: 0 };

  private readonly channels: Record<keyof FeedbackDelta, ImpulseChannel>;

  constructor(options: ImpulseOptions = {}) {
    const stiffness = options.stiffness ?? 90;
    const damping = options.damping ?? 11;
    this.channels = {
      x: makeChannel(stiffness, damping),
      y: makeChannel(stiffness, damping),
      z: makeChannel(stiffness, damping),
      rx: makeChannel(stiffness, damping),
      ry: makeChannel(stiffness, damping),
      rz: makeChannel(stiffness, damping),
    };
  }

  /** 注入一组冲量（速度）；未给的通道保持原状态。 */
  addImpulse(impulse: ImpulseVector): void {
    for (const key of Object.keys(this.channels) as (keyof FeedbackDelta)[]) {
      const value = impulse[key];
      if (value !== undefined) this.channels[key].state.velocity += value;
    }
  }

  update(ctx: TrackContext): FeedbackDelta {
    for (const key of Object.keys(this.channels) as (keyof FeedbackDelta)[]) {
      const channel = this.channels[key];
      this.delta[key] = springStep(channel.state, 0, channel.stiffness, channel.damping, ctx.dt);
    }
    return this.delta;
  }

  reset(): void {
    for (const key of Object.keys(this.channels) as (keyof FeedbackDelta)[]) {
      this.channels[key].state.value = 0;
      this.channels[key].state.velocity = 0;
      this.delta[key] = 0;
    }
  }
}

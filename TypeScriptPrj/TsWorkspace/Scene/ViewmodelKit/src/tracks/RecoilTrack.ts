/**
 * 后坐轨道：弹簧收敛的枪口上跳 + 左右摆动 + 前推。
 *
 * 后坐只影响视图模型姿态；弹道扩散由 WeaponKit 独立解析，
 * 视图层不把后坐位移反灌进射线方向。
 */

import { springStep, type SpringState } from 'scene-framework';
import type { FeedbackDelta } from '../pose/types.js';
import type { Track, TrackContext } from './Track.js';

/** 后坐弹簧刚度/阻尼与各方向增益（弧度 / 米每单位冲量）。 */
export interface RecoilOptions {
  /** 上跳刚度。 */
  readonly climbStiffness?: number;
  /** 上跳阻尼。 */
  readonly climbDamping?: number;
  /** 左右摆刚度。 */
  readonly yawStiffness?: number;
  /** 左右摆阻尼。 */
  readonly yawDamping?: number;
  /** 前推刚度。 */
  readonly kickStiffness?: number;
  /** 前推阻尼。 */
  readonly kickDamping?: number;
  /** 横滚刚度。 */
  readonly rollStiffness?: number;
  /** 横滚阻尼。 */
  readonly rollDamping?: number;
}

interface Channel {
  readonly state: SpringState;
  readonly stiffness: number;
  readonly damping: number;
}

function makeChannel(stiffness: number, damping: number): Channel {
  return { state: { value: 0, velocity: 0 }, stiffness, damping };
}

export class RecoilTrack implements Track {
  readonly delta: FeedbackDelta = { x: 0, y: 0, z: 0, rx: 0, ry: 0, rz: 0 };

  private readonly climb: Channel;
  private readonly yaw: Channel;
  private readonly kick: Channel;
  private readonly roll: Channel;

  constructor(options: RecoilOptions = {}) {
    this.climb = makeChannel(options.climbStiffness ?? 120, options.climbDamping ?? 14);
    this.yaw = makeChannel(options.yawStiffness ?? 110, options.yawDamping ?? 13);
    this.kick = makeChannel(options.kickStiffness ?? 100, options.kickDamping ?? 12);
    this.roll = makeChannel(options.rollStiffness ?? 200, options.rollDamping ?? 24);
  }

  /** 注入一次后坐冲量（上跳/左右/前推/横滚），由开火路径调用。 */
  addImpulse(climb: number, yaw: number, kick: number, roll = 0): void {
    this.climb.state.velocity += climb;
    this.yaw.state.velocity += yaw;
    this.kick.state.velocity += kick;
    this.roll.state.velocity += roll;
  }

  update(ctx: TrackContext): FeedbackDelta {
    // ADS 时后坐视觉幅度按项目侧缩放，框架只提供收敛轨道。
    const climb = springStep(this.climb.state, 0, this.climb.stiffness, this.climb.damping, ctx.dt);
    const yaw = springStep(this.yaw.state, 0, this.yaw.stiffness, this.yaw.damping, ctx.dt);
    const kick = springStep(this.kick.state, 0, this.kick.stiffness, this.kick.damping, ctx.dt);
    const roll = springStep(this.roll.state, 0, this.roll.stiffness, this.roll.damping, ctx.dt);

    this.delta.rx = climb;
    this.delta.ry = yaw;
    this.delta.z = kick;
    this.delta.rz = roll;
    this.delta.x = 0;
    this.delta.y = 0;
    return this.delta;
  }

  reset(): void {
    for (const channel of [this.climb, this.yaw, this.kick, this.roll]) {
      channel.state.value = 0;
      channel.state.velocity = 0;
    }
    this.delta.x = 0;
    this.delta.y = 0;
    this.delta.z = 0;
    this.delta.rx = 0;
    this.delta.ry = 0;
    this.delta.rz = 0;
  }
}

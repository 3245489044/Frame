/**
 * 槽位抽取轨：枪机 / 弹匣等高频部件循环。
 *
 * 与片段时间轴分离：片段是一次换弹/切枪的低频时间轴，开火要和换弹并存；
 * 槽位轨用弹簧把每发抽出量叠加进来，连发时上一发未归零、下一发继续叠。
 */

import { springStep, type SpringState } from 'scene-framework';
import type { TrackContext } from './Track.js';

/** 槽位轨刚度/阻尼与行程上限。 */
export interface SlotTrackOptions {
  readonly stiffness?: number;
  readonly damping?: number;
  /** 抽取量上限（0..1）。 */
  readonly max?: number;
}

interface SlotChannel {
  readonly state: SpringState;
  readonly stiffness: number;
  readonly damping: number;
  readonly max: number;
}

function makeChannel(options: SlotTrackOptions): SlotChannel {
  return {
    state: { value: 0, velocity: 0 },
    stiffness: options.stiffness ?? 2600,
    damping: options.damping ?? 104,
    max: options.max ?? 1,
  };
}

/** 多槽位抽取轨：键为槽位名（bolt / mag…），值为 0..1 抽取量。 */
export class SlotTrack {
  private readonly slots = new Map<string, SlotChannel>();
  private readonly defaults: SlotTrackOptions;

  constructor(defaults: SlotTrackOptions = {}) {
    this.defaults = defaults;
  }

  /** 注入一次槽位抽取冲量（速度）；槽位不存在时按默认参数创建。 */
  addImpulse(slot: string, amount: number, options: SlotTrackOptions = {}): void {
    let channel = this.slots.get(slot);
    if (!channel) {
      channel = makeChannel({ ...this.defaults, ...options });
      this.slots.set(slot, channel);
    }
    channel.state.velocity += amount;
  }

  /** 推进全部槽位弹簧，返回本帧抽取量快照。 */
  update(ctx: TrackContext): Readonly<Record<string, number>> {
    const out: Record<string, number> = {};
    for (const [slot, channel] of this.slots) {
      const next = springStep(channel.state, 0, channel.stiffness, channel.damping, ctx.dt);
      out[slot] = Math.max(0, Math.min(channel.max, next));
    }
    return out;
  }

  /** 读取某槽位当前抽取量（0..1）。 */
  amount(slot: string): number {
    return this.slots.get(slot)?.state.value ?? 0;
  }

  /** 当前全部槽位抽取量快照（供诊断/回放读取）。 */
  snapshot(): Readonly<Record<string, { amount: number }>> {
    const out: Record<string, { amount: number }> = {};
    for (const [slot, channel] of this.slots) out[slot] = { amount: channel.state.value };
    return out;
  }

  /** 清空全部槽位状态。 */
  reset(): void {
    this.slots.clear();
  }
}

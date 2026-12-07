/**
 * 数值通道：一个"可变标量 + 驱动模式 + 冲击入口"。
 *
 * 现在的实现里，同一个视觉量只能有一种驱动方式（要么 damp 追目标、
 * 要么直接赋值），所以"后坐把枪推上去、停火后慢慢归位、同时受击再抖一下"
 * 这类叠加需求只能靠新写公式。通道把"目标"和"冲击"分开：
 * - `toward(target, dt)`：本帧的期望值（可每帧变化）；
 * - `impulse(v)`：一次性速度注入（后坐、受击、落地），不需要改公式。
 */

import { clamp, damp, springStep, type SpringState } from "scene-framework";

export type ChannelMode = 'spring' | 'damp' | 'instant';

export interface ChannelOptions {
  mode?: ChannelMode;
  /** spring：刚度，越大越快贴住目标。 */
  stiffness?: number;
  /** spring：阻尼，越小越弹。 */
  damping?: number;
  /** damp：趋近速率（每秒）。 */
  lambda?: number;
  min?: number;
  max?: number;
  initial?: number;
}

export class Channel {
  readonly mode: ChannelMode;
  readonly stiffness: number;
  readonly damping: number;
  readonly lambda: number;
  readonly min: number;
  readonly max: number;

  private readonly state: SpringState = { value: 0, velocity: 0 };
  private goal = 0;

  constructor(options: ChannelOptions = {}) {
    this.mode = options.mode ?? 'damp';
    this.stiffness = options.stiffness ?? 120;
    this.damping = options.damping ?? 14;
    this.lambda = options.lambda ?? 12;
    this.min = options.min ?? Number.NEGATIVE_INFINITY;
    this.max = options.max ?? Number.POSITIVE_INFINITY;
    this.state.value = this.clamp(options.initial ?? 0);
    this.goal = this.state.value;
  }

  get value(): number {
    return this.state.value;
  }

  get velocity(): number {
    return this.state.velocity;
  }

  get target(): number {
    return this.goal;
  }

  /** 跳到某个值并清空速度：用于重置/瞬移，不产生任何动画。 */
  snap(value: number): void {
    this.state.value = this.clamp(value);
    this.state.velocity = 0;
    this.goal = this.state.value;
  }

  impulse(velocity: number): void {
    this.state.velocity += velocity;
  }

  toward(target: number, dt: number): number {
    this.goal = this.clamp(target);
    if (dt <= 0) return this.state.value;
    switch (this.mode) {
      case 'instant':
        this.state.value = this.goal;
        this.state.velocity = 0;
        break;
      case 'spring':
        springStep(this.state, this.goal, this.stiffness, this.damping, dt);
        this.state.value = this.clamp(this.state.value);
        break;
      default:
        this.state.value = this.clamp(damp(this.state.value, this.goal, this.lambda, dt));
        this.state.velocity = 0;
        break;
    }
    return this.state.value;
  }

  private clamp(value: number): number {
    return clamp(value, this.min, this.max);
  }
}

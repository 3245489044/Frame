import type { FocusResult, InteractionEntry } from "./types.js";

export interface InteractionTick<P> {
  readonly dt: number;
  /** 交互键是否按住（键鼠按住或触控按住）。 */
  readonly held: boolean;
  readonly focus: FocusResult<P> | null;
}

/** 一帧内发生的交互事件；由产品层转给 handler 与 UI。 */
export interface InteractionEvents<P> {
  /** press 类命中（可重复触发，handler 必须幂等）。 */
  pressed: InteractionEntry<P> | null;
  started: InteractionEntry<P> | null;
  cancelled: InteractionEntry<P> | null;
  cancelledProgress: number;
  completed: InteractionEntry<P> | null;
  /** 本帧仍在读条的条目。 */
  active: InteractionEntry<P> | null;
  /** 当前 hold 的 0..1 进度。 */
  progress: number;
}

/**
 * press / hold 两种交互的读条状态机。
 *
 * 关键语义：
 * - 换目标就清零（撤离、开锁都不该跨目标累计）；
 * - reset 策略松手即归零，decay 策略按秒回退（切割电缆一类需要）；
 * - 完成后必须先松开再按，避免一次按住连续触发两次。
 */
export class InteractionController<P> {
  private holding: InteractionEntry<P> | null = null;
  private progressEntry: InteractionEntry<P> | null = null;
  private elapsed = 0;
  private latch = false;

  reset(): void {
    this.holding = null;
    this.progressEntry = null;
    this.elapsed = 0;
    this.latch = false;
  }

  update(tick: InteractionTick<P>): InteractionEvents<P> {
    const events: InteractionEvents<P> = {
      pressed: null,
      started: null,
      cancelled: null,
      cancelledProgress: 0,
      completed: null,
      active: null,
      progress: 0,
    };

    const dt = Math.max(0, tick.dt);
    const focus = tick.focus && tick.focus.status === "ready" ? tick.focus.entry : null;
    const focusId = focus?.spec.id ?? null;

    // 目标变了（含离开范围）：未完成的进度作废。
    if (this.progressEntry && this.progressEntry.spec.id !== focusId) {
      if (this.holding) {
        events.cancelled = this.holding;
        events.cancelledProgress = this.ratio();
      }
      this.holding = null;
      this.progressEntry = null;
      this.elapsed = 0;
      this.latch = false;
    }
    if (focus) this.progressEntry = focus;

    if (focus && focus.spec.mode === "press" && tick.held) events.pressed = focus;

    if (focus && focus.spec.mode === "hold") {
      if (!tick.held) {
        this.latch = false;
        if (this.holding) {
          events.cancelled = this.holding;
          events.cancelledProgress = this.ratio();
          this.holding = null;
          // 松手这一帧也要吃一次衰减，和旧的 1.6×dt 手感一致。
          if (focus.spec.cancelPolicy === "reset") this.elapsed = 0;
          else this.elapsed = Math.max(0, this.elapsed - dt * focus.spec.decayPerSecond);
        } else if (focus.spec.cancelPolicy === "decay") {
          this.elapsed = Math.max(0, this.elapsed - dt * focus.spec.decayPerSecond);
        }
      } else if (!this.latch) {
        if (!this.holding) {
          this.holding = focus;
          events.started = focus;
        }
        this.elapsed += dt;
        if (this.elapsed >= focus.spec.holdSeconds) {
          events.completed = focus;
          events.progress = 1;
          this.elapsed = 0;
          this.holding = null;
          this.latch = true;
          return events;
        }
        events.active = this.holding;
      }
    }

    events.progress = this.ratio();
    return events;
  }

  /** 当前读条是谁的；没有则为 null。 */
  get activeId(): string | null {
    return this.holding?.spec.id ?? null;
  }

  private ratio(): number {
    const spec = this.progressEntry?.spec;
    if (!spec || spec.holdSeconds <= 0) return 0;
    return Math.min(1, Math.max(0, this.elapsed / spec.holdSeconds));
  }
}

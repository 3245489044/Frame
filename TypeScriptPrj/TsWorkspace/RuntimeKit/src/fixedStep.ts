/**
 * 固定步长模拟宿主：外层帧率只决定"这一帧要补几步"，不进入模拟逻辑。
 *
 * 系统按 order + id 排序，保证同配置跨运行顺序一致；追帧有上限，
 * 一次长卡顿后丢弃积压，避免"越补越慢"的死亡螺旋。
 */

import type { SimClock, SimContext, SimSystem, SimulationHost } from "./sim.js";

export interface FixedStepOptions<S extends object = object> {
  /** 固定步长（秒），默认 1/60。 */
  readonly fixedDt?: number;
  /** 单帧最多补几步，默认 8。 */
  readonly maxStepsPerFrame?: number;
  /**
   * 每个固定步末回调（系统全部跑完之后、下一步开始之前）：
   * 挂接"物理步末"阶段的事件 flush（`events.flush('physics-end')`）等步末收尾。
   */
  readonly onStepEnd?: (ctx: SimContext<S>) => void;
}

/** 时钟在内部可变，对外只暴露 SimClock 的只读形状。 */
type MutableClock = { -readonly [K in keyof SimClock]: SimClock[K] };

export class FixedStepSimulationHost<S extends object> implements SimulationHost<S> {
  readonly fixedDt: number;
  private readonly maxStepsPerFrame: number;
  private readonly onStepEnd?: (ctx: SimContext<S>) => void;
  private readonly systems = new Map<string, SimSystem<S>>();
  private readonly ordered: SimSystem<S>[] = [];
  private ctx: (MutableClock & S) | null = null;
  private accumulator = 0;
  private currentTime = 0;
  private currentTick = 0;
  private started = false;

  constructor(options: FixedStepOptions<S> = {}) {
    this.fixedDt = options.fixedDt ?? 1 / 60;
    if (!(this.fixedDt > 0)) throw new Error(`fixedDt 必须为正: ${this.fixedDt}`);
    this.maxStepsPerFrame = Math.max(1, Math.floor(options.maxStepsPerFrame ?? 8));
    this.onStepEnd = options.onStepEnd;
  }

  get time(): number {
    return this.currentTime;
  }

  get tickIndex(): number {
    return this.currentTick;
  }

  register(system: SimSystem<S>): void {
    if (this.systems.has(system.id)) throw new Error(`系统 id 重复: ${system.id}`);
    this.systems.set(system.id, system);
    this.ordered.push(system);
    this.ordered.sort((a, b) => a.order - b.order || compareId(a.id, b.id));
    if (this.started && this.ctx) system.start?.(this.ctx);
  }

  unregister(id: string): void {
    const system = this.systems.get(id);
    if (!system) return;
    if (this.started && this.ctx) system.stop?.(this.ctx);
    this.systems.delete(id);
    const index = this.ordered.indexOf(system);
    if (index >= 0) this.ordered.splice(index, 1);
  }

  start(services: S): void {
    if (this.started) throw new Error("SimulationHost 已启动");
    this.ctx = { ...services, time: 0, tickIndex: 0, dt: this.fixedDt };
    this.accumulator = 0;
    this.currentTime = 0;
    this.currentTick = 0;
    this.started = true;
    for (const system of this.ordered) system.start?.(this.ctx);
  }

  tick(frameDt: number): void {
    const ctx = this.ctx;
    if (!this.started || !ctx) return;
    this.accumulator += Math.max(0, frameDt);
    let steps = 0;
    while (this.accumulator >= this.fixedDt && steps < this.maxStepsPerFrame) {
      this.accumulator -= this.fixedDt;
      this.step(ctx);
      steps++;
    }
    // 追帧上限用尽仍有积压：丢弃，而不是让下一帧继续补。
    if (steps === this.maxStepsPerFrame && this.accumulator >= this.fixedDt) this.accumulator = 0;
  }

  stop(): void {
    const ctx = this.ctx;
    if (!this.started || !ctx) return;
    for (const system of this.ordered) system.stop?.(ctx);
    this.started = false;
    this.ctx = null;
    this.accumulator = 0;
  }

  systemIds(): readonly string[] {
    return this.ordered.map((system) => system.id);
  }

  private step(ctx: MutableClock & S): void {
    this.currentTick++;
    this.currentTime += this.fixedDt;
    ctx.time = this.currentTime;
    ctx.tickIndex = this.currentTick;
    ctx.dt = this.fixedDt;
    for (const system of this.ordered) system.update(ctx, this.fixedDt);
    this.onStepEnd?.(ctx);
  }
}

function compareId(a: string, b: string): number {
  return a < b ? -1 : a > b ? 1 : 0;
}
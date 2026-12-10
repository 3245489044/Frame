/**
 * 系统与调度。
 *
 * 对应 C# 侧的 `ISystem` / `SystemBase` / `SystemManager`：
 * 系统只拿 `EntityManager` 一个入口，`Update(dt)` 里自己查自己改。
 * TS 这边多两件事：
 *
 * 1. **上下文带模拟时钟**。C# 的 `SystemBase.Update(float deltaTime)` 只有 dt，
 *    时间要靠系统自己攒；这里把 `time/tickIndex/dt` 一起给，和产品既有的
 *    `SimContext` 同形，`FixedStepSimulationHost` 可以零转换驱动本调度器。
 * 2. **每个系统之后自动 flush 命令缓冲**。C# 用写锁保证"系统之间结构一致"，
 *    单线程下等价物就是"系统边界 = 结构变更边界"：系统内部只能写数据，
 *    要加删实体/组件就投 `world.commands`，系统退出的那一刻统一结算。
 */

import type { World } from './world.js';

export interface EcsContext {
  readonly world: World;
  /** 模拟时钟（秒），只随固定步长前进。 */
  readonly time: number;
  /** 已执行的固定步数。 */
  readonly tickIndex: number;
  /** 固定步长（秒）。 */
  readonly dt: number;
  /** 随机源/事件总线等外部服务，由宿主装配时塞进来（本包不规定形状）。 */
  readonly services?: unknown;
}

export interface EcsSystem<TContext extends EcsContext = EcsContext> {
  readonly id: string;
  /** 越小越先执行；同序按 id 字典序，保证跨运行稳定。 */
  readonly order?: number;
  start?(ctx: TContext): void;
  update(ctx: TContext, dt: number): void;
  stop?(ctx: TContext): void;
}

function compareId(a: string, b: string): number {
  return a < b ? -1 : a > b ? 1 : 0;
}

const clock: { performance?: { now(): number } } = globalThis as { performance?: { now(): number } };
const now: () => number =
  clock.performance && typeof clock.performance.now === 'function'
    ? () => clock.performance!.now()
    : () => Date.now();

/** 单系统的耗时累计（`scheduler.profile = true` 时才有数据）。 */
export interface SystemTiming {
  readonly id: string;
  readonly order: number;
  /** 执行次数。 */
  readonly calls: number;
  /** 累计耗时（毫秒）。 */
  readonly totalMs: number;
  /** 单次最长耗时（毫秒）：用来抓偶发长尾，平均值会把它稀释掉。 */
  readonly maxMs: number;
  /** 最近一次耗时（毫秒）。 */
  readonly lastMs: number;
}

export class EcsScheduler<TContext extends EcsContext = EcsContext> {
  private readonly systems = new Map<string, EcsSystem<TContext>>();
  private ordered: EcsSystem<TContext>[] = [];
  private running = false;

  /**
   * 打开逐系统计时。默认关闭：`performance.now()` 每系统两次，系统多的时候
   * 自己会变成被测对象；只在性能门禁/排障时开。
   */
  profile = false;

  private readonly timingStats = new Map<string, { calls: number; totalMs: number; maxMs: number; lastMs: number }>();

  register(system: EcsSystem<TContext>): this {
    if (this.systems.has(system.id)) throw new Error(`系统 id 重复: ${system.id}`);
    this.systems.set(system.id, system);
    this.ordered = [...this.systems.values()].sort(
      (a, b) => (a.order ?? 0) - (b.order ?? 0) || compareId(a.id, b.id),
    );
    if (this.running) system.start?.(this.lastContext!);
    return this;
  }

  unregister(id: string): void {
    const system = this.systems.get(id);
    if (!system) return;
    if (this.running) system.stop?.(this.lastContext!);
    this.systems.delete(id);
    this.ordered = this.ordered.filter((entry) => entry.id !== id);
    this.timingStats.delete(id);
  }

  get(id: string): EcsSystem<TContext> | undefined {
    return this.systems.get(id);
  }

  systemIds(): readonly string[] {
    return this.ordered.map((system) => system.id);
  }

  start(ctx: TContext): void {
    if (this.running) throw new Error('EcsScheduler 已启动');
    this.running = true;
    this.lastContext = ctx;
    for (const system of this.ordered) system.start?.(ctx);
  }

  /** 一个固定步：按序跑系统，系统之间结算结构变更。 */
  update(ctx: TContext, dt: number): void {
    if (!this.running) throw new Error('EcsScheduler 未启动：先调用 start(ctx)');
    this.lastContext = ctx;
    if (!this.profile) {
      for (const system of this.ordered) {
        system.update(ctx, dt);
        ctx.world.flush();
      }
      return;
    }
    for (const system of this.ordered) {
      const started = now();
      system.update(ctx, dt);
      this.record(system.id, now() - started);
      ctx.world.flush();
    }
  }

  /** 逐系统耗时快照，按执行顺序排列；未开 `profile` 时为空。 */
  timings(): readonly SystemTiming[] {
    const result: SystemTiming[] = [];
    for (const system of this.ordered) {
      const entry = this.timingStats.get(system.id);
      if (!entry) continue;
      result.push({
        id: system.id,
        order: system.order ?? 0,
        calls: entry.calls,
        totalMs: entry.totalMs,
        maxMs: entry.maxMs,
        lastMs: entry.lastMs,
      });
    }
    return result;
  }

  /** 清空累计：跑门禁前先归零，避免预热帧混进统计。 */
  resetTimings(): void {
    this.timingStats.clear();
  }

  private record(id: string, elapsed: number): void {
    const entry = this.timingStats.get(id);
    if (!entry) {
      this.timingStats.set(id, { calls: 1, totalMs: elapsed, maxMs: elapsed, lastMs: elapsed });
      return;
    }
    entry.calls++;
    entry.totalMs += elapsed;
    entry.lastMs = elapsed;
    if (elapsed > entry.maxMs) entry.maxMs = elapsed;
  }

  stop(ctx: TContext): void {
    if (!this.running) return;
    for (const system of this.ordered) system.stop?.(ctx);
    this.running = false;
  }

  private lastContext: TContext | null = null;
}

/** 把 `{ world, time, tickIndex, dt }` 装成一个上下文；`services` 原样透传。 */
export function ecsContext(
  world: World,
  time: number,
  tickIndex: number,
  dt: number,
  services?: unknown,
): EcsContext {
  return { world, time, tickIndex, dt, services };
}

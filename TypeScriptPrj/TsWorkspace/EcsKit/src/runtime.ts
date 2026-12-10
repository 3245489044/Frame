/**
 * `EcsRuntime`：把"世界 + 调度器 + 时钟"装配成一个可被宿主直接驱动的整体。
 *
 * 存在的理由不是省几行代码，而是把一条**踩过两次的规则**写进框架：
 *
 * > `ctx.time` 是**本帧起始时刻**。宿主给了时间戳就以它为准、帧末不回写；
 * > 没给才按 `dt` 自累加。
 *
 * 为什么必须这样：状态/冷却这类判定是 `until <= now`，而 `dt` 逐帧累加求和与宿主
 * 算的 `frame * dt` 在半帧边界上会分叉（`3 <= 2.9999999999999996` 为假，
 * `3 <= 3.0000000000000004` 为真）。产品侧实测过：多算一拍 dot、多烧 0.133 hp。
 * 这类差异不会报错，只会在"和旧实现比"时暴露——所以规则不能靠每处 `step` 各写一遍。
 *
 * 第二个约定：**系统之后的收尾**（落残渣、同步空间索引、回收网格）必须发生在
 * "本帧系统跑完"与"时钟推进"之间。`afterSystems` 就是这个槽位；它的回调由产品在
 * 构造期绑一次（`this.flush = () => ...`），每帧不产生闭包。
 */

import { EcsScheduler, ecsContext, type EcsContext, type EcsSystem, type SystemTiming } from './systems.js';
import { World } from './world.js';

export interface EcsRuntimeOptions<TContext extends EcsContext = EcsContext> {
  /** 复用一个已经建好的世界（门面已经暴露 `world` 字段时用；不给就自己 new 一个）。 */
  readonly world?: World;
  /** 系统组：构造时注册并 `start`。之后仍可通过 `runtime.scheduler.register` 追加。 */
  readonly systems?: readonly EcsSystem<TContext>[];
  /** 塞进 `ctx.services` 的外部服务（本包不规定形状，产品自己定类型）。 */
  readonly services?: unknown;
}

export class EcsRuntime<TContext extends EcsContext = EcsContext> {
  readonly world: World;
  readonly scheduler = new EcsScheduler<TContext>();
  private readonly services: unknown;
  private clock = 0;
  private tick = 0;
  private started = false;

  constructor(options: EcsRuntimeOptions<TContext> = {}) {
    this.world = options.world ?? new World();
    this.services = options.services;
    for (const system of options.systems ?? []) this.scheduler.register(system);
    // 零系统也允许 start：后注册的系统会被 `register` 立刻补一次 `start`。
    this.scheduler.start(ecsContext(this.world, 0, 0, 0, this.services) as TContext);
    this.started = true;
  }

  /** 本帧起始时刻（秒）。帧外读它拿到的是"上一帧起始"，与产品的 `clock` 同义。 */
  get time(): number {
    return this.clock;
  }

  /** 已执行的固定步数。 */
  get tickIndex(): number {
    return this.tick;
  }

  get isStarted(): boolean {
    return this.started;
  }

  /**
   * 一个固定步：`step(dt)` 自累加时钟，`step(dt, hostTime)` 以宿主时刻为准。
   *
   * `afterSystems` 在系统全部跑完、命令缓冲结算之后调用，**早于**时钟自累加——
   * 它读到的 `runtime.time` 仍是本帧起始时刻，和系统里读到的一致。
   */
  step(dt: number, time?: number, afterSystems?: (ctx: TContext) => void): void {
    if (!this.started) throw new Error('EcsRuntime 已停止：不能再 step');
    if (time !== undefined) this.clock = time;
    this.tick += 1;
    const ctx = this.context(dt);
    this.scheduler.update(ctx, dt);
    afterSystems?.(ctx);
    if (time === undefined) this.clock += dt;
  }

  /**
   * 清空世界（换局/换图）。**不重置时钟与步数**：宿主的时间轴是连续的，
   * 清空的是内容，不是"第几帧"。
   */
  clear(): void {
    this.world.clear();
  }

  /** 系统收尾（换局/卸载）：调用每个系统的 `stop`，之后不能再 `step`。 */
  stop(): void {
    if (!this.started) return;
    this.scheduler.stop(this.context(0));
    this.started = false;
  }

  /** 打开/关闭逐系统计时。关闭时顺带清空累计——半开的统计没有意义。 */
  setProfiling(enabled: boolean): void {
    this.scheduler.profile = enabled;
    if (!enabled) this.scheduler.resetTimings();
  }

  get profiling(): boolean {
    return this.scheduler.profile;
  }

  timings(): readonly SystemTiming[] {
    return this.scheduler.timings();
  }

  resetTimings(): void {
    this.scheduler.resetTimings();
  }

  private context(dt: number): TContext {
    return ecsContext(this.world, this.clock, this.tick, dt, this.services) as TContext;
  }
}

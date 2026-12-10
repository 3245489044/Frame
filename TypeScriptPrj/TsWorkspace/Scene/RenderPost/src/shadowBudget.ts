/**
 * 动态投影预算。
 *
 * `renderer.shadowMap.autoUpdate = false` 是为了省下每帧一次全场景阴影 pass，
 * 但 `markShadowsDirty()` 只在换图时调用一次——于是会动的敌人、刚打开的箱盖
 * 投出的影子永远停在原位。画面不会报错，只会"看起来不对"。
 *
 * 这不适合改成 `autoUpdate = true`（全场景每帧重算代价翻倍），也不适合
 * "有东西在动就每帧重算"。折中：静态变更立即重算一次；动态投影体按固定
 * 频率（默认 12Hz）重算。12Hz 的影子在 60fps 下是"每 5 帧更新一次"，
 * 肉眼只能看到一点点拖影，成本却只有逐帧的 1/5。
 *
 * 为什么不能用"影子位移不足一格就跳过"来进一步省（2026-12-10 实测否掉）：
 * 本工程一张阴影贴图覆盖 261 m / 4096 texel ≈ 0.064 m 一格，而敌人步速 ≥ 0.8 m/s，
 * 在 12Hz 的最小间隔里位移已经有 2–3 格；只有"活敌长时间站桩不动"才会落到一格以内，
 * spawn 机位连测 61 帧一次都没出现（`slept 0`）。站桩时又恰恰是 `hasMotion()` 为假、
 * 本来就不刷新的状态。所以这条判据在当前内容上收益恒为 0，只在"敌人站着对峙"时才可能省——
 * 而它会让待机动画（转身、掏枪）的影子最多滞后一个兜底间隔，属于拿画质换看不见的收益。
 *
 * 纯逻辑，无 three 依赖，可直接单测。
 */

export class ShadowBudget {
  /** 动态投影体的重算间隔（秒）。0 表示每帧重算，等价于关掉预算。 */
  readonly dynamicInterval: number;

  private staticDirty = false;
  private active = false;
  private accumulator = 0;

  constructor(dynamicInterval = 1 / 12) {
    this.dynamicInterval = dynamicInterval;
  }

  /** 静态几何变化（换图、放新道具、开盖）：下一帧立即重算一次。 */
  markStatic(): void {
    this.staticDirty = true;
  }

  /**
   * 本帧是否有会动的投影体（活着的敌人、正在倒地的尸体）。
   *
   * 由 false → true 时把累加器填满，让"敌人刚出现"的那一帧就有正确影子，
   * 不必等一个间隔；从 true → false 时保留累加器，下次出现仍会立刻刷新。
   */
  setDynamic(active: boolean): void {
    if (active && !this.active) this.accumulator = this.dynamicInterval;
    this.active = active;
  }

  /**
   * 推进时间并返回本帧是否需要重算阴影。
   *
   * `dynamicRelevant` 是宿主给出的"这一帧会动的投影体里，有没有谁的影子可能上屏"。
   * 为 false 时**不兑现**这次动态刷新，也不清空累加器——累加器继续攒着，等投影体
   * 进画面后立刻补刷一次。静态变更（`markStatic`）不受这个开关影响：内容变了就必须重算。
   */
  consume(dt: number, dynamicRelevant = true): boolean {
    this.accumulator += Math.max(0, dt);
    if (this.staticDirty) {
      this.staticDirty = false;
      this.accumulator = 0;
      return true;
    }
    if (this.active && this.accumulator >= this.dynamicInterval) {
      if (!dynamicRelevant) return false;
      this.accumulator = 0;
      return true;
    }
    return false;
  }

  /** 当前是否处于动态投影状态（调试/统计用）。 */
  get dynamicActive(): boolean {
    return this.active;
  }
}

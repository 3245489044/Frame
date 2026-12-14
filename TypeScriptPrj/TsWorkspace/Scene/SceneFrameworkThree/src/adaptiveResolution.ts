/**
 * 自适应分辨率控制器（纯逻辑，无 three / DOM 依赖）。
 *
 * 职责：在离散倍率档位之间调度动态分辨率，带统计窗口、降档冷却与升档快帧窗口，
 * 避免一次尖峰掉帧连锁成每秒两次 render target 重建。
 *
 * 与渲染器解耦：控制器只维护档位与统计状态，档位变化时通过回调通知宿主重建
 * 视口 / RT；不读 URL、不碰渲染器、不持有场景对象。
 */

/** 控制器可配置项；缺省值沿用既有标定口径。 */
export interface AdaptiveResolutionOptions {
  /** 离散分辨率档位倍率（从低到高）。 */
  readonly steps?: readonly number[];
  /** 判定为慢帧的帧时间阈值（秒），超过即考虑降档。 */
  readonly slowFrame?: number;
  /** 判定为快帧的帧时间阈值（秒），低于即累计快帧窗口。 */
  readonly fastFrame?: number;
  /** 统计窗口长度（秒），窗口攒够才计算平均帧时间。 */
  readonly window?: number;
  /** 降档 / 升档后的冷却（秒），冷却内不再换档。 */
  readonly cooldown?: number;
  /** 连续快帧多少次才升一档。 */
  readonly fastWindowsNeeded?: number;
}

/** 默认档位：0.6–1.0，五档覆盖低到高的调节范围。 */
const DEFAULT_STEPS: readonly number[] = [0.6, 0.7, 0.8, 0.9, 1.0];

export class AdaptiveResolutionController {
  private readonly steps: readonly number[];
  private readonly slowFrame: number;
  private readonly fastFrame: number;
  private readonly windowSeconds: number;
  private readonly cooldownSeconds: number;
  private readonly fastWindowsNeeded: number;

  /** 当前档位下标（指向 `steps`）。 */
  private step: number;
  /** 当前分辨率倍率。 */
  private renderScale: number;
  /** 换档剩余冷却（秒）。 */
  private cooldown = 0;
  /** 连续快帧窗口计数。 */
  private fastWindows = 0;
  /** 统计窗口内累计帧时间。 */
  private perfTime = 0;
  /** 统计窗口内累计帧数。 */
  private perfFrames = 0;
  /** 锁定后控制器不再介入（采集 / 基线对照用）。 */
  private locked = false;

  constructor(options: AdaptiveResolutionOptions = {}) {
    this.steps = options.steps ?? DEFAULT_STEPS;
    this.slowFrame = options.slowFrame ?? 0.024;
    this.fastFrame = options.fastFrame ?? 0.015;
    this.windowSeconds = options.window ?? 0.5;
    this.cooldownSeconds = options.cooldown ?? 3;
    this.fastWindowsNeeded = options.fastWindowsNeeded ?? 6;
    this.step = this.steps.length - 1;
    this.renderScale = this.steps[this.step];
  }

  /** 当前分辨率倍率（0.6–1.0）。 */
  get scale(): number {
    return this.renderScale;
  }

  /** 当前是否处于锁定状态。 */
  get isLocked(): boolean {
    return this.locked;
  }

  /**
   * 锁死动态分辨率。锁定后档位回到最高（1.0），控制器不再介入；
   * 解锁后从最高档重新起算。
   */
  setLocked(locked: boolean): void {
    this.locked = locked;
    if (locked) {
      this.step = this.steps.length - 1;
      this.renderScale = this.steps[this.step];
      this.cooldown = 0;
      this.fastWindows = 0;
    }
  }

  /**
   * 回到最高档（1.0），冷却与快帧窗口清零。
   * 用于画质降档后：分辨率与画质预算重新对齐，避免"降档 + 降分辨率"叠两次。
   */
  resetScale(): void {
    this.step = this.steps.length - 1;
    this.renderScale = this.steps[this.step];
    this.cooldown = this.cooldownSeconds;
    this.fastWindows = 0;
  }

  /**
   * 推进一帧的时间统计；档位变化时调用 `onScaleChanged` 通知宿主重建视口 / RT。
   *
   * @param dt 帧间隔（秒）。
   * @param onScaleChanged 档位发生变化时的回调；宿主在回调内重推视口。
   * @returns 本帧是否发生了档位变化。
   */
  track(dt: number, onScaleChanged: () => void): boolean {
    if (this.locked) return false;

    this.cooldown = Math.max(0, this.cooldown - dt);
    this.perfTime += Math.min(dt, 0.1);
    this.perfFrames++;
    if (this.perfTime < this.windowSeconds) return false;

    const avg = this.perfTime / this.perfFrames;
    this.perfTime = 0;
    this.perfFrames = 0;
    if (this.cooldown > 0) return false;

    // 慢帧：降一档；冷却期内不再动。
    if (avg > this.slowFrame && this.step > 0) {
      this.step--;
      this.renderScale = this.steps[this.step];
      this.cooldown = this.cooldownSeconds;
      this.fastWindows = 0;
      onScaleChanged();
      return true;
    }

    // 快帧：攒够连续窗口才升一档，避免一帧快帧就把分辨率推回去。
    if (avg < this.fastFrame && this.step < this.steps.length - 1) {
      this.fastWindows++;
      if (this.fastWindows >= this.fastWindowsNeeded) {
        this.step++;
        this.renderScale = this.steps[this.step];
        this.cooldown = this.cooldownSeconds;
        this.fastWindows = 0;
        onScaleChanged();
        return true;
      }
      return false;
    }

    this.fastWindows = 0;
    return false;
  }
}

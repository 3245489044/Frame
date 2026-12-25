/**
 * 帧需求调度契约（FrameDemand · B1）。
 *
 * 问题背景：宿主（模型面板 / 检视舞台）的 rAF 循环目前每帧无条件提交整条渲染链路——
 * 相机不动、场景不动、灯光不动时也在跑阴影 / 主 pass / 后处理，GPU 常驻满载。
 *
 * 本模块只承载与引擎无关的**帧需求状态机**（零 THREE / DOM 依赖）：
 * - `invalidate(reason)`：显式声明"下一帧必须画"（挂载/摘除、阴影置脏、显示参数变更等）；
 * - `needsFrame()`：本帧是否需要提交渲染（显式置脏、或处于动画态）；
 * - `commitRendered()` / `commitSkipped()`：帧结束记账（消费脏位 / 计入空闲跳过）；
 * - `setAnimated(on)`：宿主存在逐帧驱动的动画源（天空 uTime / 后处理 grain 等）时退化回逐帧渲染；
 * - `snapshot()`：只读统计，供渲染成本账本与验收读数。
 *
 * 纪律：调用方不得只看 `invalidate` 计数判断画面正确——真正的"状态是否变了"由适配层的
 * 场景状态摘要（`sceneFrameDigest`）兜底，`invalidate` 只负责立即置脏与归因记账。
 */

export interface FrameDemandStats {
  /** 显式置脏次数（含原因归因计数之和）。 */
  readonly invalidations: number;
  /** 按原因归因的显式置脏次数。 */
  readonly reasons: Readonly<Record<string, number>>;
  /** 实际提交渲染的帧数。 */
  readonly renderedFrames: number;
  /** 状态未变而跳过提交的帧数。 */
  readonly skippedFrames: number;
  /** 当前是否处于动画态（动画态下每帧都需要提交）。 */
  readonly animated: boolean;
  /** 当前脏位（不看动画态）。 */
  readonly dirty: boolean;
  /** 脏位代际：每次 `invalidate` 递增，供外部差量判定。 */
  readonly version: number;
}

export class FrameDemand {
  private dirtyFlag = true;
  private animatedFlag: boolean;
  private generation = 0;
  private invalidations = 0;
  private rendered = 0;
  private skipped = 0;
  private readonly reasons = new Map<string, number>();

  constructor(options: { readonly animated?: boolean; readonly initiallyDirty?: boolean } = {}) {
    this.animatedFlag = options.animated === true;
    this.dirtyFlag = options.initiallyDirty !== false;
  }

  get dirty(): boolean {
    return this.dirtyFlag;
  }

  get animated(): boolean {
    return this.animatedFlag;
  }

  get version(): number {
    return this.generation;
  }

  /** 显式声明下一帧必须渲染；`reason` 仅用于归因统计（空串归入 `unspecified`）。 */
  invalidate(reason = 'manual'): void {
    const key = reason.length > 0 ? reason : 'unspecified';
    this.dirtyFlag = true;
    this.invalidations += 1;
    this.reasons.set(key, (this.reasons.get(key) ?? 0) + 1);
    this.generation += 1;
  }

  /** 切换动画态：动画态下 `needsFrame()` 恒为 true；由动转静时保持原有脏位。 */
  setAnimated(on: boolean): void {
    this.animatedFlag = on === true;
  }

  /** 本帧是否需要提交渲染。 */
  needsFrame(): boolean {
    return this.animatedFlag || this.dirtyFlag;
  }

  /** 帧已实际提交：消费脏位并记账。 */
  commitRendered(): void {
    this.dirtyFlag = false;
    this.rendered += 1;
  }

  /** 帧因状态未变而跳过：保持脏位原样（此时必为干净）并记账。 */
  commitSkipped(): void {
    this.skipped += 1;
  }

  /** 只读统计快照（原因表按次数降序无关，按键名稳定拷贝）。 */
  snapshot(): FrameDemandStats {
    const reasons: Record<string, number> = {};
    for (const key of [...this.reasons.keys()].sort()) {
      reasons[key] = this.reasons.get(key) ?? 0;
    }
    return {
      invalidations: this.invalidations,
      reasons,
      renderedFrames: this.rendered,
      skippedFrames: this.skipped,
      animated: this.animatedFlag,
      dirty: this.dirtyFlag,
      version: this.generation,
    };
  }
}
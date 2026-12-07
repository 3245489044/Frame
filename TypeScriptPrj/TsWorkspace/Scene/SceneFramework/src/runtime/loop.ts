/**
 * 引擎无关的帧循环。不碰 requestAnimationFrame / DOM；
 * 平台适配器负责把每帧 dt 喂给 `tick`，或用 `run` 绑定外部调度器。
 *
 * - 回调签名 `(dt: number, time: number) => void`；
 * - 提供停止/重置语义，重复 start 不挂多个调度；
 * - 最大步长钳制，避免切后台后单帧巨大 dt 击穿物理/动画。
 */

export interface LoopOptions {
  /** 单帧 dt 上限（秒）；超过按上限截断，默认 0.1。 */
  maxDt?: number;
}

export type FrameCallback = (dt: number, time: number) => void;

export class FrameLoop {
  private readonly maxDt: number;
  private listeners: FrameCallback[] = [];
  private running = false;
  private elapsed = 0;
  private lastTimestamp: number | null = null;

  constructor(options: LoopOptions = {}) {
    this.maxDt = options.maxDt ?? 0.1;
  }

  /** 注册每帧回调；返回取消订阅函数。 */
  onTick(callback: FrameCallback): () => void {
    this.listeners.push(callback);
    return () => {
      this.listeners = this.listeners.filter((item) => item !== callback);
    };
  }

  get isRunning(): boolean {
    return this.running;
  }

  get time(): number {
    return this.elapsed;
  }

  /** 启动循环；外部调度器周期性调用 `tick`。 */
  start(): void {
    this.running = true;
    this.lastTimestamp = null;
  }

  /** 停止调度；已注册回调保留，可再次 start。 */
  stop(): void {
    this.running = false;
    this.lastTimestamp = null;
  }

  /** 累计时间归零；不清空回调。 */
  reset(): void {
    this.elapsed = 0;
    this.lastTimestamp = null;
  }

  /**
   * 推进一帧。
   * @param timestamp 当前时间（秒）；省略时按内部 1 秒步长推。
   * @returns 实际进入回调的 dt（已钳制）。
   */
  tick(timestamp?: number): number {
    if (!this.running) return 0;

    const now = timestamp ?? this.elapsed + 1;
    let dt = this.lastTimestamp === null ? 0 : now - this.lastTimestamp;
    this.lastTimestamp = now;
    dt = Math.min(Math.max(dt, 0), this.maxDt);
    this.elapsed += dt;

    for (const callback of this.listeners) {
      callback(dt, this.elapsed);
    }
    return dt;
  }

  /** 清空全部回调并停止。 */
  dispose(): void {
    this.stop();
    this.listeners = [];
  }
}

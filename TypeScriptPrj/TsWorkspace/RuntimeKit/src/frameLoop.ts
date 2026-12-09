export type UpdateFn = (dt: number, elapsed: number) => void;

/** 时钟与调度端口。注入它就能在 Node / 测试里驱动同一套循环。 */
export interface FrameScheduler {
  request(callback: (now: number) => void): number;
  cancel(handle: number): void;
  now(): number;
}

export interface FrameLoopOptions {
  /** 单帧 dt 上限（秒），默认 0.05：避免切后台回来后物理/计时爆炸。 */
  maxDelta?: number;
  /** 缺省使用 requestAnimationFrame；仅在 start() 时解析，纯 Node 引用本包不会报错。 */
  scheduler?: FrameScheduler;
}

function rafScheduler(): FrameScheduler {
  const scope = globalThis as {
    requestAnimationFrame?: (cb: (now: number) => void) => number;
    cancelAnimationFrame?: (handle: number) => void;
    performance?: { now(): number };
  };
  if (!scope.requestAnimationFrame || !scope.cancelAnimationFrame) {
    throw new Error('FrameLoop: 未注入 scheduler，且当前环境没有 requestAnimationFrame');
  }
  return {
    request: (callback) => scope.requestAnimationFrame!(callback),
    cancel: (handle) => scope.cancelAnimationFrame!(handle),
    now: () => (scope.performance ? scope.performance.now() : Date.now()),
  };
}

/**
 * 帧循环：固定上限的 dt 夹紧 + 累计 elapsed。
 * 负 dt 被钳到 0（时间戳回退时计时与衰减不会反向累积）。
 */
export class FrameLoop {
  private handle = 0;
  private last = 0;
  private elapsed = 0;
  private running = false;
  private scheduler: FrameScheduler | null = null;

  constructor(
    private readonly update: UpdateFn,
    private readonly options: FrameLoopOptions = {},
  ) {}

  start(): void {
    if (this.running) return;
    this.scheduler ??= this.options.scheduler ?? rafScheduler();
    this.running = true;
    this.last = this.scheduler.now();
    this.handle = this.scheduler.request(this.tick);
  }

  stop(): void {
    if (!this.running) return;
    this.running = false;
    this.scheduler?.cancel(this.handle);
  }

  get elapsedSeconds(): number {
    return this.elapsed;
  }

  private readonly tick = (now: number): void => {
    if (!this.running || !this.scheduler) return;
    const maxDelta = this.options.maxDelta ?? 0.05;
    const dt = Math.max(0, Math.min((now - this.last) / 1000, maxDelta));
    this.last = now;
    this.elapsed += dt;
    // 先把下一帧排上再跑 update：单帧抛错不能把整个循环断掉。
    // 之前是先 update 后 request，任何一次异常都会让循环永久停摆，
    // 玩家看到的就是"画面定格、时间不走、按键没反应"，且没有任何提示。
    this.handle = this.scheduler.request(this.tick);
    this.update(dt, this.elapsed);
  };
}
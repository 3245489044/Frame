/**
 * 帧成本采集器：把"峰值"从一句形容词变成可复现的数字。
 *
 * 口径（与 Docs/性能峰值采集框架-2026-12-10.md 对齐）：
 * - 帧时间取相邻两次 `endFrame` 的真实间隔，不受主循环 dt 钳制影响；
 * - 峰值不是平均值，而是「分段 P99」+「最差 10 帧窗口均值」+「单帧绘制调用最大值」；
 * - warmup 段（着色器编译/建图/首帧）单独统计，不混进稳态 P99。
 *
 * 这里刻意不 import three：采样器只认数字，渲染侧通过 `endFrame(stats)` 喂进来。
 * 全局单例由调用方持有（产品侧是 `src/perf` 里的 `perfSampler`），本模块只管机制。
 */

export type PerfPhase = 'warmup' | 'steady' | 'combat' | 'custom';

/** 渲染侧每帧上报的计数；缺省字段按 0 处理。 */
export interface PerfRenderStats {
  calls: number;
  triangles: number;
  programs?: number;
  textures?: number;
  geometries?: number;
  /** 当前动态分辨率倍率。 */
  scale?: number;
  quality?: string;
  dpr?: number;
}

export interface PerfFrame {
  ms: number;
  calls: number;
  triangles: number;
  phase: PerfPhase;
}

export interface PerfBucket {
  frames: number;
  p50: number;
  p95: number;
  p99: number;
  max: number;
  fps: number;
  callsPeak: number;
}

export interface PerfProfile {
  budgetMs: number;
  /** 单帧绘制调用预算；0 表示只观测不判定。 */
  callsBudget: number;
  note?: string;
}

/** 预算档位：前两档对齐抖音官方内存/帧率红线，桌面档只做回归对比。 */
export const PERF_PROFILES: Record<string, PerfProfile> = {
  'mobile-low': { budgetMs: 33.3, callsBudget: 800, note: 'Android 低端 / iOS 低端，30fps 档' },
  'mobile-mid': { budgetMs: 16.6, callsBudget: 800, note: 'Android 中端 / iPhone 11，60fps 档' },
  desktop: { budgetMs: 16.6, callsBudget: 2400, note: '桌面独显 1080p' },
  'desktop-unlocked': { budgetMs: 16.6, callsBudget: 0, note: '只记录，不判定' },
};

export interface PerfSnapshot {
  version: 1;
  capturedAt: string;
  profile: string;
  budgetMs: number;
  callsBudget: number;
  frames: number;
  countedFrames: number;
  durationMs: number;
  p50: number;
  p95: number;
  p99: number;
  max: number;
  meanFps: number;
  /** P99/P50，衡量抖动而不是单纯快慢。 */
  jitter: number;
  /** 最差连续 10 帧的平均帧时间——玩家真正感知到的卡顿。 */
  worst10Ms: number;
  /** 超过 2 倍预算的帧数。 */
  longFrames: number;
  callsPeak: number;
  callsP50: number;
  trianglesPeak: number;
  byPhase: Record<string, PerfBucket>;
  verdict: 'pass' | 'fail' | 'unknown';
  reasons: string[];
}

const CAPACITY = 4096;
/** 超过 2s 的间隔视为切后台/断点/建图，不是帧成本。 */
const MAX_GAP_MS = 2000;
/** 少于此帧数不给结论，避免"跑了 20 帧就说达标"。 */
const MIN_FRAMES = 60;

function percentile(sorted: readonly number[], p: number): number {
  if (sorted.length === 0) return 0;
  const index = (sorted.length - 1) * p;
  const low = Math.floor(index);
  const high = Math.ceil(index);
  if (low === high) return sorted[low];
  return sorted[low] + (sorted[high] - sorted[low]) * (index - low);
}

function bucket(frames: readonly PerfFrame[]): PerfBucket {
  if (frames.length === 0) {
    return { frames: 0, p50: 0, p95: 0, p99: 0, max: 0, fps: 0, callsPeak: 0 };
  }
  const ms = frames.map((frame) => frame.ms).sort((a, b) => a - b);
  const sum = ms.reduce((total, value) => total + value, 0);
  return {
    frames: frames.length,
    p50: percentile(ms, 0.5),
    p95: percentile(ms, 0.95),
    p99: percentile(ms, 0.99),
    max: ms[ms.length - 1],
    fps: sum > 0 ? (frames.length * 1000) / sum : 0,
    callsPeak: frames.reduce((peak, frame) => Math.max(peak, frame.calls), 0),
  };
}

/** 最差连续 window 帧的平均帧时间。 */
function worstWindow(frames: readonly PerfFrame[], window: number): number {
  if (frames.length < window) return frames.reduce((peak, frame) => Math.max(peak, frame.ms), 0);
  let sum = 0;
  for (let i = 0; i < window; i += 1) sum += frames[i].ms;
  let worst = sum / window;
  for (let i = window; i < frames.length; i += 1) {
    sum += frames[i].ms - frames[i - window].ms;
    worst = Math.max(worst, sum / window);
  }
  return worst;
}

export class PerfSampler {
  /** 采集开关；打开时渲染侧必须关掉 `info.autoReset` 并每帧清零。 */
  enabled = false;
  private frames: PerfFrame[] = [];
  private lastAt = 0;
  private phase: PerfPhase = 'warmup';

  setEnabled(on: boolean): void {
    this.enabled = on;
    if (on) this.reset();
  }

  reset(): void {
    this.frames = [];
    this.lastAt = 0;
    this.phase = 'warmup';
  }

  mark(phase: PerfPhase): void {
    this.phase = phase;
  }

  get currentPhase(): PerfPhase {
    return this.phase;
  }

  get frameCount(): number {
    return this.frames.length;
  }

  /** 本帧被跳过（暂停/结算），下一帧不把空档算成帧成本。 */
  skip(): void {
    this.lastAt = 0;
  }

  endFrame(stats: PerfRenderStats | null, now = performance.now()): void {
    if (!this.enabled) return;
    if (this.lastAt > 0) {
      const ms = now - this.lastAt;
      if (ms > 0 && ms <= MAX_GAP_MS) {
        this.frames.push({
          ms,
          calls: stats?.calls ?? 0,
          triangles: stats?.triangles ?? 0,
          phase: this.phase,
        });
        if (this.frames.length > CAPACITY) this.frames.shift();
      }
    }
    this.lastAt = now;
  }

  snapshot(profileKey = 'desktop'): PerfSnapshot {
    const profile = PERF_PROFILES[profileKey] ?? PERF_PROFILES.desktop;
    const counted = this.frames.filter((frame) => frame.phase !== 'warmup');
    const all = this.frames;

    const byPhase: Record<string, PerfBucket> = {};
    for (const key of ['warmup', 'steady', 'combat', 'custom'] as PerfPhase[]) {
      const group = all.filter((frame) => frame.phase === key);
      if (group.length > 0) byPhase[key] = bucket(group);
    }

    const overall = bucket(counted.length > 0 ? counted : all);
    const ms = (counted.length > 0 ? counted : all).map((frame) => frame.ms).sort((a, b) => a - b);
    const total = ms.reduce((sum, value) => sum + value, 0);
    const budget = profile.budgetMs;

    const snapshot: PerfSnapshot = {
      version: 1,
      capturedAt: new Date().toISOString(),
      profile: profileKey,
      budgetMs: budget,
      callsBudget: profile.callsBudget,
      frames: all.length,
      countedFrames: counted.length,
      durationMs: total,
      p50: overall.p50,
      p95: overall.p95,
      p99: overall.p99,
      max: overall.max,
      meanFps: overall.fps,
      jitter: overall.p50 > 0 ? overall.p99 / overall.p50 : 0,
      worst10Ms: worstWindow(counted.length > 0 ? counted : all, 10),
      longFrames: (counted.length > 0 ? counted : all).filter((frame) => frame.ms > budget * 2).length,
      callsPeak: overall.callsPeak,
      callsP50: percentile(
        (counted.length > 0 ? counted : all).map((frame) => frame.calls).sort((a, b) => a - b),
        0.5,
      ),
      trianglesPeak: (counted.length > 0 ? counted : all).reduce((peak, frame) => Math.max(peak, frame.triangles), 0),
      byPhase,
      verdict: 'unknown',
      reasons: [],
    };

    const reasons: string[] = [];
    if (snapshot.countedFrames < MIN_FRAMES) {
      reasons.push(`有效帧不足 ${MIN_FRAMES}（实际 ${snapshot.countedFrames}），不下结论`);
      snapshot.reasons = reasons;
      return snapshot;
    }
    if (snapshot.p99 > budget) reasons.push(`P99 ${snapshot.p99.toFixed(1)}ms > 预算 ${budget}ms`);
    if (snapshot.jitter > 2) reasons.push(`抖动 P99/P50 = ${snapshot.jitter.toFixed(2)} > 2.0`);
    if (profile.callsBudget > 0 && snapshot.callsPeak > profile.callsBudget) {
      reasons.push(`单帧调用 ${snapshot.callsPeak} > 预算 ${profile.callsBudget}`);
    }
    snapshot.verdict = reasons.length === 0 ? 'pass' : 'fail';
    snapshot.reasons = reasons;
    return snapshot;
  }
}
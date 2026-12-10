/**
 * 音乐压低（ducking）：**事件驱动**的增益自动化。
 *
 * 为什么不用压缩器侧链：WebAudio 没有侧链端口，`DynamicsCompressorNode` 只有
 * 常规输入。把 SFX 干声接进压缩器输入、再把压缩器输出接回干声，闭合出来的
 * 是一条反馈环；压缩器的 lookahead 又让这条环逃过了"无延迟环消音"，结果是
 * 一次开火就把它永久点燃成一个不衰减的持续音。所以这里不做信号侧链，改成
 * "谁响了，谁就把音乐往下按一下"：SFX 播放时调用 `trigger(level)`，用
 * `AudioParam` 的自动化完成 attack → hold → release。
 *
 * 只碰一个 GainNode 的参数，不改接线，因此不可能造出环。
 */

import type { MusicDuckingOptions } from "./types.js";

const clamp01 = (value: number): number => Math.max(0, Math.min(1, value));

export interface MusicDucker {
  /** 音乐总线的基准增益（= musicGain）；切歌或改音量后重设。 */
  setBase(gain: number): void;
  /** 一次 SFX 触发；level 为该次发声的瞬时峰值（0..1），低于 threshold 忽略。 */
  trigger(level?: number): void;
  /** 立即进入 release（例如局末收束）。 */
  release(): void;
  /** 当前是否处于压低（含 release 尾巴）。 */
  readonly ducked: boolean;
  dispose(): void;
}

export function createMusicDucker(
  ctx: BaseAudioContext,
  target: AudioParam,
  options: MusicDuckingOptions = {},
): MusicDucker {
  const duckScale = clamp01(options.duckGain ?? 0.45);
  const attack = Math.max(0.001, options.attackSeconds ?? 0.03);
  const hold = Math.max(0, options.holdSeconds ?? 0.12);
  const releaseSeconds = Math.max(0.02, options.releaseSeconds ?? 0.28);
  const threshold = clamp01(options.threshold ?? 0);

  let base = 1;
  let ducked = false;
  let timer: ReturnType<typeof setTimeout> | null = null;

  const clearTimer = (): void => {
    if (timer !== null) clearTimeout(timer);
    timer = null;
  };

  /** 安排 release：保持窗口结束才开始回弹，避免每一发都重压造成泵动。 */
  const armRelease = (): void => {
    clearTimer();
    timer = setTimeout(() => {
      timer = null;
      ducked = false;
      // 指数回弹：时间常数取 release/3，约 3 个时间常数后回到基准。
      target.setTargetAtTime(base, ctx.currentTime, releaseSeconds / 3);
    }, hold * 1000);
  };

  return {
    setBase(gain) {
      base = clamp01(gain);
      if (!ducked) target.value = base;
    },
    trigger(level = 1) {
      if (level < threshold) return;
      if (!ducked) {
        ducked = true;
        const now = ctx.currentTime;
        target.cancelScheduledValues(now);
        target.setTargetAtTime(base * duckScale, now, attack / 3);
      }
      // 保持窗口顺延：连射时音乐一直是压着的，不会一下一下地喘。
      armRelease();
    },
    release() {
      if (!ducked) return;
      clearTimer();
      ducked = false;
      target.setTargetAtTime(base, ctx.currentTime, releaseSeconds / 3);
    },
    get ducked() {
      return ducked;
    },
    dispose() {
      clearTimer();
      ducked = false;
    },
  };
}

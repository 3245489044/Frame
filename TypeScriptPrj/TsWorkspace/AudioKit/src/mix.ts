/**
 * 混音总线拓扑：整个 kit 里**唯一**决定"谁接到谁"的地方。
 *
 * 拓扑刻意保持无环：
 *
 *   sfx / music / ambience ─→ dry ─┬──────────────→ master ─→ limiter ─→ destination
 *                                  └─(混响发送)─→ convolver → wet ─┘
 *
 * 这里不提供"把 SFX 接进压缩器输入"这类写法。WebAudio 的
 * `DynamicsCompressorNode` 没有侧链端口，只有常规输入；一旦
 * `dry → compressor → dry` 被接上，压缩器 6ms 的 lookahead 就等效于环路里的
 * 延迟节点，浏览器不会按"无延迟环"消音，而是让环路增益（dryGain × 压缩器）
 * 稳定在 1 附近**自激**：任何一次开火都会把它点燃，此后永久输出一个不衰减的
 * 持续音。音乐压低因此改为事件驱动（见 `duck.ts`），不再走音频信号侧链。
 *
 * 所有混音数字集中在本文件与 `MIX_DEFAULTS`，kit 不再内联常量。
 */

import { makeImpulse } from "./impulse.js";
import type { LimiterOptions, MixOptions, ReverbOptions } from "./types.js";

const clamp01 = (value: number): number => Math.max(0, Math.min(1, value));

/** 混音缺省值：与具体游戏无关的"安全出厂设置"。 */
export const MIX_DEFAULTS: {
  volume: number;
  masterGain: number;
  dryGain: number;
  musicGain: number;
  reverb: Required<Pick<ReverbOptions, "seconds" | "decay" | "wet">>;
  limiter: Required<Pick<LimiterOptions, "threshold" | "ratio" | "attack" | "release" | "knee">>;
} = {
  volume: 1,
  /** 总线上限，给多音叠加留 6dB 余量。 */
  masterGain: 0.5,
  dryGain: 0.92,
  musicGain: 0.8,
  reverb: { seconds: 0.45, decay: 2.6, wet: 0.34 },
  /** 只在接近满刻度时介入的软限幅，避免连射叠节点削波。 */
  limiter: { threshold: -1, ratio: 20, attack: 0.003, release: 0.25, knee: 0 },
};

export interface MixGraph {
  /** 总音量节点：`setVolume` 只改这里。 */
  readonly master: GainNode;
  /** 干声总线：SFX 与音乐、环境音最终都经过它。 */
  readonly dry: GainNode;
  /** 音乐总线：ducking 的唯一作用点。 */
  readonly music: GainNode;
  /** 环境循环音总线。 */
  readonly ambience: GainNode;
  /** 混响发送端；`reverb: false` 时为 null。 */
  readonly reverbSend: AudioNode | null;
  setVolume(value: number): void;
  dispose(): void;
}

export function createMixGraph(ctx: BaseAudioContext, options: MixOptions = {}): MixGraph {
  const volume = clamp01(options.volume ?? MIX_DEFAULTS.volume);
  const masterGain = Math.max(0, options.masterGain ?? MIX_DEFAULTS.masterGain);

  const master = ctx.createGain();
  master.gain.value = volume * masterGain;

  // 限幅器：串在 master 之后、destination 之前，只处理已经完成混音的求和信号。
  const limiterOptions = options.limiter === undefined ? MIX_DEFAULTS.limiter : options.limiter;
  let limiter: DynamicsCompressorNode | null = null;
  if (limiterOptions) {
    limiter = ctx.createDynamicsCompressor();
    limiter.threshold.value = limiterOptions.threshold ?? MIX_DEFAULTS.limiter.threshold;
    limiter.knee.value = limiterOptions.knee ?? MIX_DEFAULTS.limiter.knee;
    limiter.ratio.value = limiterOptions.ratio ?? MIX_DEFAULTS.limiter.ratio;
    limiter.attack.value = limiterOptions.attack ?? MIX_DEFAULTS.limiter.attack;
    limiter.release.value = limiterOptions.release ?? MIX_DEFAULTS.limiter.release;
    master.connect(limiter);
    limiter.connect(ctx.destination);
  } else {
    master.connect(ctx.destination);
  }

  const dry = ctx.createGain();
  dry.gain.value = Math.max(0, options.dryGain ?? MIX_DEFAULTS.dryGain);
  dry.connect(master);

  // 混响只做"发送"：convolver 的输入由调用方显式接，输出经 wet 回 master。
  const reverbOptions = options.reverb === undefined ? MIX_DEFAULTS.reverb : options.reverb;
  let reverbSend: AudioNode | null = null;
  let convolver: ConvolverNode | null = null;
  let wet: GainNode | null = null;
  if (reverbOptions) {
    convolver = ctx.createConvolver();
    convolver.buffer = makeImpulse(
      ctx,
      reverbOptions.seconds ?? MIX_DEFAULTS.reverb.seconds,
      reverbOptions.decay ?? MIX_DEFAULTS.reverb.decay,
    );
    wet = ctx.createGain();
    wet.gain.value = clamp01(reverbOptions.wet ?? MIX_DEFAULTS.reverb.wet);
    convolver.connect(wet);
    wet.connect(master);
    reverbSend = convolver;
  }

  const music = ctx.createGain();
  music.gain.value = clamp01(options.musicGain ?? MIX_DEFAULTS.musicGain);
  music.connect(dry);

  const ambience = ctx.createGain();
  ambience.gain.value = 1;
  ambience.connect(dry);

  return {
    master,
    dry,
    music,
    ambience,
    reverbSend,
    setVolume(value) {
      master.gain.value = clamp01(value) * masterGain;
    },
    dispose() {
      music.disconnect();
      ambience.disconnect();
      dry.disconnect();
      convolver?.disconnect();
      wet?.disconnect();
      limiter?.disconnect();
      master.disconnect();
    },
  };
}

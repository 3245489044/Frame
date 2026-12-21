/**
 * AudioKit 装配层：音色预烘、播放、总线接线、事件驱动 ducking。
 *
 * 混音数字（总线增益、干湿比、限幅、环境淡出）全部来自 options 与 `mix.ts`
 * 的 `MIX_DEFAULTS`，本文件不再内联"0.5 / 0.92 / 0.34"这类魔法值；音色层只
 * 关心"这一枪听起来是什么"，不关心"整体多大声"。
 */

import { createClipChannel } from "./clip.js";
import { createMusicDucker, type MusicDucker } from "./duck.js";
import { makeNoiseBuffer } from "./impulse.js";
import { createMixGraph, MIX_DEFAULTS } from "./mix.js";
import { createMusicPlayer } from "./music.js";
import { createMusicStateMachine, MUSIC_STATE_DEFAULTS } from "./musicState.js";
import { bedLayer, noiseLayer, toneLayer } from "./render.js";
import { createSpatialSource } from "./spatial.js";
import type { AudioKit, KitOptions, PlayOptions, VoiceSpec } from "./types.js";
import type { SpatialSource } from "./spatial.js";
import { VoiceBudget } from "./voiceBudget.js";
import type { VoiceSlot } from "./voiceBudget.js";

const clamp01 = (value: number): number => Math.max(0, Math.min(1, value));

/** 兜底音的出厂形状：三角波比方波少一层刺耳的奇次谐波。 */
const FALLBACK_DEFAULTS = { wave: "triangle" as OscillatorType, peak: 0.18, dur: 0.09 };

/** 环境循环音的淡出与停源窗口（秒）；淡入优先用 VoiceSpec.loop.fadeIn。 */
const AMBIENCE_FADE_OUT_SECONDS = 0.35;
const AMBIENCE_STOP_TAIL_SECONDS = 0.4;

/** 配置未给 ducking 时的空实现：API 恒在，但不动任何增益。 */
const inertDucker = (): MusicDucker => ({
  setBase() {},
  trigger() {},
  release() {},
  ducked: false,
  dispose() {},
});

/**
 * 音色声明的静态校验。
 * 这些错误如果拖到运行时，表现只是“某一声没响”或“某一声变成蜂鸣”，
 * 很难定位，所以在建 kit 时就抛。
 */
export function assertVoices(voices: readonly VoiceSpec[]): void {
  const seen = new Set<string>();
  for (const voice of voices) {
    if (!voice.id) throw new Error("voice 缺少 id");
    if (seen.has(voice.id)) throw new Error(`voice id 重复: ${voice.id}`);
    seen.add(voice.id);
    if (!(voice.duration > 0)) throw new Error(`voice ${voice.id} 的 duration 必须大于 0`);
    if (voice.layers.length === 0) throw new Error(`voice ${voice.id} 没有任何层`);
    for (const layer of voice.layers) {
      if (!(layer.dur > 0)) throw new Error(`voice ${voice.id} 有层的 dur 不合法`);
      if ((layer.delay ?? 0) < 0) throw new Error(`voice ${voice.id} 有层的 delay 为负`);
      if (layer.kind === "bed") {
        if (!(layer.gain >= 0)) throw new Error(`voice ${voice.id} 有床层的 gain 不合法`);
      } else if (!(layer.gain > 0)) {
        throw new Error(`voice ${voice.id} 有层的 gain 不合法`);
      }
    }
    if (voice.fallback) {
      if (!(voice.fallback.freq > 0)) throw new Error(`voice ${voice.id} 的兜底频率必须大于 0`);
      if (voice.fallback.peak !== undefined && !(voice.fallback.peak >= 0 && voice.fallback.peak <= 1)) {
        throw new Error(`voice ${voice.id} 的兜底峰值必须落在 [0, 1]`);
      }
      if (voice.fallback.dur !== undefined && !(voice.fallback.dur > 0)) {
        throw new Error(`voice ${voice.id} 的兜底时长必须大于 0`);
      }
    }
    if (voice.limit) {
      const { maxConcurrent, minIntervalSeconds } = voice.limit;
      if (maxConcurrent !== undefined && !(maxConcurrent >= 1)) {
        throw new Error(`voice ${voice.id} 的 maxConcurrent 必须不小于 1`);
      }
      if (minIntervalSeconds !== undefined && !(minIntervalSeconds >= 0)) {
        throw new Error(`voice ${voice.id} 的 minIntervalSeconds 不能为负`);
      }
    }
    if (voice.budget) {
      const { group, priority } = voice.budget;
      if (group !== undefined && !(typeof group === "string" && group.length > 0)) {
        throw new Error(`voice ${voice.id} 的 budget.group 必须是非空字符串`);
      }
      if (priority !== undefined && !Number.isFinite(priority)) {
        throw new Error(`voice ${voice.id} 的 budget.priority 必须是有限数`);
      }
    }
  }
}

export function createAudioKit(ctx: BaseAudioContext, options: KitOptions): AudioKit {
  assertVoices(options.voices);

  const voices = new Map(options.voices.map((voice) => [voice.id, voice]));
  const timers = new Set<ReturnType<typeof setTimeout>>();
  // 声部预算与虚拟语音：所有 play()（静态音色与运行时 registerVoice 的新音色）都走这一张优先级表。
  const voiceBudget = new VoiceBudget(options.voiceBudget);

  const later = (fn: () => void, ms: number): void => {
    if (typeof setTimeout !== "function") return;
    const id = setTimeout(() => {
      timers.delete(id);
      fn();
    }, ms);
    timers.add(id);
  };

  // 旧字段（volume/dryGain/reverb）向 mix 平滑映射；显式 mix 永远优先。
  const mix = createMixGraph(ctx, {
    volume: options.mix?.volume ?? options.volume,
    masterGain: options.mix?.masterGain,
    dryGain: options.mix?.dryGain ?? options.dryGain,
    musicGain: options.mix?.musicGain ?? options.music?.musicGain ?? MIX_DEFAULTS.musicGain,
    reverb: options.mix?.reverb ?? options.reverb,
    limiter: options.mix?.limiter,
  });

  // 音乐压低：事件驱动，作用点只有音乐总线的增益，不参与信号接线。
  const ducker = options.music?.ducking
    ? createMusicDucker(ctx, mix.music.gain, options.music.ducking)
    : inertDucker();
  ducker.setBase(mix.music.gain.value);

  const noise = makeNoiseBuffer(ctx, options.noiseSeconds ?? 1);
  const buffers = new Map<string, AudioBuffer>();
  const Offline =
    options.offline ?? (typeof OfflineAudioContext !== "undefined" ? OfflineAudioContext : undefined);

  const bake = (voice: VoiceSpec): Promise<void> => {
    if (!Offline) return Promise.resolve();
    let offline: OfflineAudioContext;
    try {
      offline = new Offline(1, Math.max(1, Math.ceil(ctx.sampleRate * voice.duration)), ctx.sampleRate);
    } catch {
      return Promise.resolve();
    }
    const out = offline.createGain();
    out.gain.value = 1;
    out.connect(offline.destination);
    for (const layer of voice.layers) {
      if (layer.kind === "noise") noiseLayer(offline, out, noise, layer);
      else if (layer.kind === "tone") toneLayer(offline, out, layer);
      else bedLayer(offline, out, layer, voice.loop !== undefined);
    }
    return offline
      .startRendering()
      .then((buffer) => {
        buffers.set(voice.id, buffer);
      })
      .catch((error: unknown) => {
        // 烘焙失败不再静默：缺资产的听感必须能追到原因，而不是听成"没声音"。
        console.warn(`[audio-kit] voice "${voice.id}" 预烘失败，播放时将走兜底: ${String(error)}`);
      });
  };

  const ready = Offline
    ? Promise.all(options.voices.map((voice) => bake(voice))).then(() => undefined)
    : Promise.resolve();

  // ---- 并发闸门：连射/密集脚步时防节点堆积 ----------------------------------
  const active = new Map<string, Set<AudioScheduledSourceNode>>();
  const lastAt = new Map<string, number>();

  const admit = (spec: VoiceSpec): boolean => {
    const limit = spec.limit;
    if (!limit) return true;
    const now = ctx.currentTime;
    const minInterval = limit.minIntervalSeconds ?? 0;
    if (minInterval > 0) {
      const last = lastAt.get(spec.id);
      if (last !== undefined && now - last < minInterval) return false;
    }
    const cap = limit.maxConcurrent ?? 0;
    if (cap > 0) {
      const set = active.get(spec.id);
      if (set && set.size >= cap) return false;
    }
    lastAt.set(spec.id, now);
    return true;
  };

  const track = (id: string, node: AudioScheduledSourceNode, onEnded?: () => void): void => {
    let set = active.get(id);
    if (!set) {
      set = new Set();
      active.set(id, set);
    }
    set.add(node);
    node.onended = () => {
      set?.delete(node);
      onEnded?.();
    };
  };

  /** 合成峰值：层的 gain 求和（0..1），用作 ducking 触发判据与环境音定量。 */
  const voicePeak = (spec: VoiceSpec): number => {
    let peak = 0;
    for (const layer of spec.layers) peak += layer.gain;
    return clamp01(peak);
  };

  /** 缓冲未就绪时的实时兜底模板由 `startVoice` 里的兜底分支消费；未声明 fallback 就安静地不发声，不臆造蜂鸣。 */

  // ---- 环境循环音：单槽，切 id 时淡出旧源 ------------------------------------
  let ambienceId: string | null = null;
  let ambienceSource: AudioBufferSourceNode | null = null;
  let ambienceGain: GainNode | null = null;

  const ambience = (id: string | null): void => {
    if (id === ambienceId) return;

    const previousSource = ambienceSource;
    const previousGain = ambienceGain;
    const previousSpec = ambienceId ? voices.get(ambienceId) : undefined;
    ambienceSource = null;
    ambienceGain = null;
    ambienceId = null;

    if (previousSource) {
      const fade = previousSpec?.loop?.fadeOut ?? AMBIENCE_FADE_OUT_SECONDS;
      previousGain?.gain.setTargetAtTime(0.0001, ctx.currentTime, Math.max(0.05, fade / 3));
      later(() => {
        try {
          previousSource.stop();
        } catch {
          /* 已停止 */
        }
      }, fade * 1000 + AMBIENCE_STOP_TAIL_SECONDS * 1000);
    }
    if (id === null) return;

    const spec = voices.get(id);
    const buffer = buffers.get(id);
    if (!spec?.loop || !buffer) return;

    const source = ctx.createBufferSource();
    source.buffer = buffer;
    source.loop = true;
    const filter = ctx.createBiquadFilter();
    filter.type = "lowpass";
    filter.frequency.value = spec.loop.filterHz;
    filter.Q.value = spec.loop.q ?? 0.5;
    const gain = ctx.createGain();
    gain.gain.value = 0.0001;
    source.connect(filter);
    filter.connect(gain);
    gain.connect(mix.ambience);
    gain.gain.setTargetAtTime(spec.loop.gain, ctx.currentTime, spec.loop.fadeIn ?? 0.8);
    source.start();

    ambienceId = id;
    ambienceSource = source;
    ambienceGain = gain;
  };

  /** 立刻停掉环境源（dispose 用，不走淡出）。 */
  const stopAmbience = (): void => {
    const source = ambienceSource;
    ambienceSource = null;
    ambienceGain = null;
    ambienceId = null;
    if (!source) return;
    try {
      source.stop();
    } catch {
      /* 已停止 */
    }
  };

  // ---- 声部预算接线：实体声部 / 虚拟语音的起播、抢占与续播 ---------------------------
  interface PlaybackParams {
    readonly gain: number;
    readonly pan: number;
    readonly dryOnly: boolean;
    readonly rate: number;
  }
  interface LiveVoice {
    readonly voiceId: string;
    readonly params: PlaybackParams;
    readonly source: AudioScheduledSourceNode;
  }
  /** 实体声部：预算槽位 token → 正在发声的源节点与重放参数（被抢占 / 续播都要用它）。 */
  const live = new Map<number, LiveVoice>();
  /** 虚拟语音 token → 重放参数：请求被拒或被抢占时记下，腾槽续播时按原参数（gain / pan / dryOnly）起播。 */
  const waiting = new Map<number, PlaybackParams>();

  const DEFAULT_PLAYBACK: PlaybackParams = { gain: 1, pan: 0, dryOnly: false, rate: 1 };

  /** 释放槽位并把腾出的容量按优先级续播给虚拟语音（预算内部已完成排序与登记，这里只负责重新起播）。 */
  const settle = (token: number, now: number): void => {
    for (const item of voiceBudget.release(token, now)) {
      const params = waiting.get(item.voice.token) ?? DEFAULT_PLAYBACK;
      waiting.delete(item.voice.token);
      startVoice(item.slot, params);
    }
  };

  /** 实体声部自然结束（或兜底振荡器播完）：归还槽位并尝试续播虚拟语音；被抢占的声部已从 live 删除，不会重复归还。 */
  const onVoiceEnded = (token: number): void => {
    if (!live.has(token)) return;
    live.delete(token);
    settle(token, ctx.currentTime);
  };

  /** 按预算槽位起播实体声部：`slot.offset > 0` 表示续播（从已播位置接入）。 */
  const startVoice = (slot: VoiceSlot, params: PlaybackParams): void => {
    const spec = voices.get(slot.voiceId);
    if (!spec) {
      settle(slot.token, ctx.currentTime);
      return;
    }
    const buffer = buffers.get(slot.voiceId);
    if (!buffer) {
      // 缓冲未就绪：走实时兜底；未声明 fallback 就安静地不发声，并立即归还槽位避免预算被空占。
      const shape = spec.fallback;
      if (!shape) {
        settle(slot.token, ctx.currentTime);
        return;
      }
      const start = ctx.currentTime;
      const duration = shape.dur ?? FALLBACK_DEFAULTS.dur;
      const node = ctx.createGain();
      node.gain.setValueAtTime((shape.peak ?? FALLBACK_DEFAULTS.peak) * params.gain, start);
      node.gain.exponentialRampToValueAtTime(0.0001, start + duration);
      const osc = ctx.createOscillator();
      osc.type = shape.wave ?? FALLBACK_DEFAULTS.wave;
      osc.frequency.value = shape.freq;
      osc.connect(node);
      node.connect(mix.dry);
      live.set(slot.token, { voiceId: slot.voiceId, params, source: osc });
      osc.onended = () => onVoiceEnded(slot.token);
      osc.start(start);
      osc.stop(start + duration + 0.02);
      return;
    }

    const source = ctx.createBufferSource();
    source.buffer = buffer;
    source.playbackRate.value = params.rate * (0.94 + Math.random() * 0.12);
    const node = ctx.createGain();
    node.gain.value = params.gain;
    const pan = ctx.createStereoPanner();
    pan.pan.value = Math.max(-1, Math.min(1, params.pan));
    source.connect(node);
    node.connect(pan);
    pan.connect(mix.dry);
    if (mix.reverbSend && !params.dryOnly) pan.connect(mix.reverbSend);
    live.set(slot.token, { voiceId: slot.voiceId, params, source });
    track(slot.voiceId, source, () => onVoiceEnded(slot.token));
    if (slot.offset > 0.001) source.start(0, slot.offset);
    else source.start();
  };

  // ---- 播放 ------------------------------------------------------------------
  const play = (id: string, playOptions: PlayOptions = {}): void => {
    const spec = voices.get(id);
    if (!spec) return;
    if (!admit(spec)) return;

    const gain = playOptions.gain ?? 1;
    const params: PlaybackParams = {
      gain,
      pan: playOptions.pan ?? 0,
      dryOnly: playOptions.dryOnly ?? false,
      rate: playOptions.rate ?? 1,
    };
    const now = ctx.currentTime;
    const decision = voiceBudget.request({
      voiceId: id,
      group: spec.budget?.group,
      priority: playOptions.priority ?? spec.budget?.priority,
      duration: spec.duration,
      now,
    });

    if (!decision.granted) {
      // 预算不足：不发声，但把重放参数记到虚拟语音名下（位置由预算表按时间推进）。
      if (decision.virtual) waiting.set(decision.virtual.token, params);
      return;
    }

    // 抢占：停掉被顶替的实体声部，重放参数转记到它的虚拟语音名下（腾槽后按优先级从已播位置续播）。
    for (const lost of decision.preempted) {
      const record = live.get(lost.token);
      if (record) {
        live.delete(lost.token);
        try {
          record.source.stop();
        } catch {
          /* 已停止 */
        }
        if (lost.virtual) waiting.set(lost.virtual.token, record.params);
      } else if (lost.virtual) {
        waiting.set(lost.virtual.token, params);
      }
    }

    startVoice(decision.slot, params);

    // 只有瞬态音效参与压低：循环床（雨声）自己不该把音乐按下去。
    if (!spec.loop) ducker.trigger(voicePeak(spec) * gain);
  };

  /** 运行时登记新音色：与静态音色同一张 voices 表、同一张声部预算表，预烘完即可 play。 */
  const registerVoice = async (spec: VoiceSpec): Promise<void> => {
    if (voices.has(spec.id)) return;
    assertVoices([spec]);
    voices.set(spec.id, spec);
    await bake(spec);
  };

  let spatialSource: SpatialSource | undefined;
  const spatial = (): SpatialSource => {
    if (!spatialSource) {
      spatialSource = createSpatialSource(ctx, options.spatial);
      spatialSource.connect(mix.dry);
    }
    return spatialSource;
  };

  const clips = createClipChannel(ctx, mix.dry, options.clips);
  const music = createMusicPlayer(ctx, {
    output: mix.music,
    clips,
    crossfade: options.music?.crossfade,
  });
  const musicState = createMusicStateMachine(options.music?.hysteresis ?? MUSIC_STATE_DEFAULTS);

  return {
    ready,
    has: (id) => voices.has(id),
    play,
    registerVoice,
    ambience,
    setVolume(value) {
      mix.setVolume(clamp01(value));
    },
    dispose() {
      stopAmbience();
      for (const id of timers) clearTimeout(id);
      timers.clear();
      for (const voice of live.values()) {
        try {
          voice.source.stop();
        } catch {
          /* 已停止 */
        }
      }
      live.clear();
      waiting.clear();
      voiceBudget.clear();
      music.dispose();
      clips.dispose();
      spatialSource?.disconnect();
      ducker.dispose();
      buffers.clear();
      active.clear();
      lastAt.clear();
      mix.dispose();
    },
    clips,
    music,
    musicState,
    mix,
    ducker,
    voiceBudget,
    get spatial() {
      return spatial();
    },
  };
}

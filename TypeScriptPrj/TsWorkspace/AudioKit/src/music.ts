/**
 * 音乐轨：曲目由若干 stem 组成，状态切换时整轨交叉淡化，层可运行中热切。
 *
 * 本模块只管"播哪首、哪层开/关、播头在哪"，素材取自 ClipChannel：
 * stem 的 `clip` 是 ClipChannel 里的资产 id，**落点是本曲目的 stem 总线**，
 * 这样才能受音乐增益与 ducking 约束（直接接干声等于绕过整条音乐链）。
 * 没有资产时该 stem 安全跳过，不产生半截节点，也不假装有声音——
 * `audible()` 明确告诉调用方"这条轨现在是不是真的在响"。
 */

import type { ClipChannel } from "./clip.js";
import type { MusicTrackSpec, StemSpec } from "./types.js";

export interface MusicPlayerOptions {
  output: AudioNode;
  clips: ClipChannel;
  /** 默认交叉淡化秒数，可被 playTrack 入参覆盖。 */
  crossfade?: number;
  /** 层的默认淡入淡出秒数（stem 未声明 fadeIn/fadeOut 时）。 */
  stemFade?: number;
}

export interface MusicPlayer {
  loadTrack(spec: MusicTrackSpec): void;
  playTrack(id: string, crossfadeSeconds?: number): void;
  /** 淡出当前曲目并清空当前态；用于 idle/局末收束。 */
  fadeOut(seconds?: number): void;
  /** 运行中启用/停用某一层：已起播则原地淡入/淡出，不等下一次切轨。 */
  setStemEnabled(stemId: string, enabled: boolean): void;
  /** 该层当前是否在发声（未声明、无资产、被停用都为 false）。 */
  isStemActive(stemId: string): boolean;
  currentTrack(): string | null;
  /** 当前曲目是否至少有一层真的在发声（缺资产时为 false）。 */
  audible(): boolean;
  playhead(): number;
  dispose(): void;
}

/** fade 后延迟断开节点；所有定时器集中在表里，dispose 时一次清空。 */
const FADE_TAIL_MS = 120;

export function createMusicPlayer(ctx: BaseAudioContext, options: MusicPlayerOptions): MusicPlayer {
  const tracks = new Map<string, MusicTrackSpec>();
  const stemEnabled = new Map<string, boolean>();
  const timers = new Set<ReturnType<typeof setTimeout>>();

  let current: string | null = null;
  let activeSpec: MusicTrackSpec | null = null;
  let activeBus: GainNode | null = null;
  const activeStems = new Map<string, GainNode>();
  let anchor = 0;

  const later = (fn: () => void, ms: number): void => {
    if (typeof setTimeout !== "function") return;
    const id = setTimeout(() => {
      timers.delete(id);
      fn();
    }, ms);
    timers.add(id);
  };

  const scheduleDisconnect = (node: AudioNode, fadeSeconds: number): void => {
    later(() => {
      try {
        node.disconnect();
      } catch {
        /* 已断开 */
      }
    }, Math.max(0.05, fadeSeconds) * 1000 + FADE_TAIL_MS);
  };

  const ramp = (gain: AudioParam, value: number, seconds: number): void => {
    gain.setTargetAtTime(value, ctx.currentTime, Math.max(0.05, seconds / 3));
  };

  const startStem = (spec: MusicTrackSpec, stem: StemSpec, fade: number): void => {
    if (!activeBus || !stem.clip || activeStems.has(stem.id)) return;
    const bus = ctx.createGain();
    bus.gain.value = 0.0001;
    bus.connect(activeBus);
    activeStems.set(stem.id, bus);
    ramp(bus.gain, stem.gain ?? 1, stem.fadeIn ?? fade);
    // 关键：stem 采样落在 stem 总线上，音乐增益与 ducking 才生效；
    // 循环区间由曲目给（烘焙产物整段即循环），逐层可覆盖。
    options.clips.play(stem.clip, {
      loop: true,
      output: bus,
      loopStart: stem.loopStart ?? spec.loopStart,
      loopEnd: stem.loopEnd ?? spec.loopEnd,
    });
  };

  const stopStem = (stemId: string, fade: number): void => {
    const bus = activeStems.get(stemId);
    if (!bus) return;
    activeStems.delete(stemId);
    ramp(bus.gain, 0.0001, fade);
    scheduleDisconnect(bus, fade);
  };

  const fadeOutBus = (bus: GainNode | null, fadeSeconds: number): void => {
    if (!bus) return;
    ramp(bus.gain, 0.0001, fadeSeconds);
    scheduleDisconnect(bus, fadeSeconds);
  };

  /** 收掉上一轨残留的 stem 总线；新轨只启停自己的层，不叠加旧轨层。 */
  const disposeStems = (fadeSeconds: number): void => {
    for (const id of [...activeStems.keys()]) stopStem(id, fadeSeconds);
    activeStems.clear();
  };

  const playTrack = (id: string, crossfadeSeconds?: number): void => {
    const spec = tracks.get(id);
    if (!spec) return;
    // 幂等：同一首重入不退化成"重建总线 + 重新起播"（每帧调 setMusicState 的
    // 装配点会走到这里）。
    if (current === id) return;

    const fade = crossfadeSeconds ?? options.crossfade ?? 0.3;

    fadeOutBus(activeBus, fade);
    disposeStems(fade);
    const bus = ctx.createGain();
    bus.gain.value = 0.0001;
    bus.connect(options.output);
    activeBus = bus;
    activeSpec = spec;

    for (const stem of spec.stems) {
      if (stemEnabled.get(stem.id) === false) continue;
      startStem(spec, stem, fade);
    }

    ramp(bus.gain, spec.gain ?? 1, fade);
    current = id;
    anchor = ctx.currentTime;
  };

  const fadeOut = (seconds?: number): void => {
    const fade = seconds ?? options.crossfade ?? 0.3;
    fadeOutBus(activeBus, fade);
    disposeStems(fade);
    activeBus = null;
    activeSpec = null;
    current = null;
  };

  const isStemActive = (stemId: string): boolean => activeStems.has(stemId);

  const audible = (): boolean => {
    if (current === null) return false;
    for (const stemId of activeStems.keys()) {
      const stem = activeSpec?.stems.find((item) => item.id === stemId);
      if (stem?.clip && options.clips.has(stem.clip)) return true;
    }
    return false;
  };

  return {
    loadTrack(spec) {
      tracks.set(spec.id, spec);
    },
    playTrack,
    fadeOut,
    setStemEnabled(stemId, enabled) {
      stemEnabled.set(stemId, enabled);
      // 运行中热切：当前曲目正好有这个层，就地淡入/淡出，不打断其它层。
      if (!activeSpec || !activeBus || current === null) return;
      const stem = activeSpec.stems.find((item) => item.id === stemId);
      if (!stem) return;
      if (enabled) startStem(activeSpec, stem, stem.fadeIn ?? options.stemFade ?? 0.4);
      else stopStem(stemId, stem.fadeOut ?? options.stemFade ?? 0.4);
    },
    isStemActive,
    currentTrack: () => current,
    audible,
    playhead: () => (current === null ? 0 : ctx.currentTime - anchor),
    dispose() {
      for (const id of timers) clearTimeout(id);
      timers.clear();
      fadeOutBus(activeBus, 0.2);
      disposeStems(0.2);
      activeBus = null;
      activeSpec = null;
      tracks.clear();
      stemEnabled.clear();
      current = null;
    },
  };
}

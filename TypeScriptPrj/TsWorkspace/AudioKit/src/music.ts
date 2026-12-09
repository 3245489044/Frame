/**
 * 音乐轨：曲目由若干 stem 组成，状态切换时整轨交叉淡化。
 *
 * 本模块只管"播哪首、哪层开/关、播头在哪"，素材取自 ClipChannel；
 * 没有资产时所有 stem 安全跳过，不产生半截节点。具体曲目的分层启停
 * （同一曲目按状态加层）由 `setStemEnabled` 记录意图，随下一次播放生效。
 */

import type { ClipChannel } from "./clip.js";
import type { MusicTrackSpec } from "./types.js";

export interface MusicPlayerOptions {
  output: AudioNode;
  clips: ClipChannel;
  /** 默认交叉淡化秒数，可被 playTrack 入参覆盖。 */
  crossfade?: number;
}

export interface MusicPlayer {
  loadTrack(spec: MusicTrackSpec): void;
  playTrack(id: string, crossfadeSeconds?: number): void;
  /** 淡出当前曲目并清空当前态；用于 idle/局末收束。 */
  fadeOut(seconds?: number): void;
  setStemEnabled(stemId: string, enabled: boolean): void;
  currentTrack(): string | null;
  playhead(): number;
  dispose(): void;
}

export function createMusicPlayer(ctx: BaseAudioContext, options: MusicPlayerOptions): MusicPlayer {
  const tracks = new Map<string, MusicTrackSpec>();
  const stemEnabled = new Map<string, boolean>();

  let current: string | null = null;
  let activeBus: GainNode | null = null;
  let activeStems = new Map<string, GainNode>();
  let anchor = 0;

  const scheduleDisconnect = (node: AudioNode, fadeSeconds: number): void => {
    if (typeof setTimeout !== "function") return;
    setTimeout(() => {
      try {
        node.disconnect();
      } catch {
        /* 已断开 */
      }
    }, Math.max(0.05, fadeSeconds) * 1000 + 120);
  };

  const fadeOutBus = (bus: GainNode | null, fadeSeconds: number): void => {
    if (!bus) return;
    bus.gain.setTargetAtTime(0.0001, ctx.currentTime, Math.max(0.05, fadeSeconds / 3));
    scheduleDisconnect(bus, fadeSeconds);
  };

  /** 收掉上一轨残留的 stem 总线；新轨只启停自己的层，不叠加旧轨层。 */
  const disposeStems = (fadeSeconds: number): void => {
    for (const bus of activeStems.values()) {
      bus.gain.setTargetAtTime(0.0001, ctx.currentTime, Math.max(0.05, fadeSeconds / 3));
      scheduleDisconnect(bus, fadeSeconds);
    }
    activeStems = new Map();
  };

  const playTrack = (id: string, crossfadeSeconds?: number): void => {
    const spec = tracks.get(id);
    if (!spec) return;
    const fade = crossfadeSeconds ?? options.crossfade ?? 0.3;

    fadeOutBus(activeBus, fade);
    disposeStems(fade);
    const bus = ctx.createGain();
    bus.gain.value = 0.0001;
    bus.connect(options.output);
    activeBus = bus;

    for (const stem of spec.stems) {
      if (!stem.clip) continue;
      const enabled = stemEnabled.get(stem.id) ?? true;
      if (!enabled) continue;
      const stemBus = ctx.createGain();
      stemBus.gain.value = 0.0001;
      stemBus.connect(bus);
      activeStems.set(stem.id, stemBus);
      const stemFade = stem.fadeIn ?? fade;
      stemBus.gain.setTargetAtTime(stem.gain ?? 1, ctx.currentTime, Math.max(0.05, stemFade / 3));
      options.clips.play(stem.clip, { loop: true });
    }

    bus.gain.setTargetAtTime(1, ctx.currentTime, Math.max(0.05, fade / 3));
    current = id;
    anchor = ctx.currentTime;
  };

  const fadeOut = (seconds?: number): void => {
    const fade = seconds ?? options.crossfade ?? 0.3;
    fadeOutBus(activeBus, fade);
    disposeStems(fade);
    activeBus = null;
    current = null;
  };

  return {
    loadTrack(spec) {
      tracks.set(spec.id, spec);
    },
    playTrack,
    fadeOut,
    setStemEnabled(stemId, enabled) {
      stemEnabled.set(stemId, enabled);
    },
    currentTrack: () => current,
    playhead: () => (current === null ? 0 : ctx.currentTime - anchor),
    dispose() {
      fadeOutBus(activeBus, 0.2);
      disposeStems(0.2);
      activeBus = null;
      tracks.clear();
      stemEnabled.clear();
      current = null;
    },
  };
}

import { createClipChannel } from "./clip.js";
import { createMusicPlayer } from "./music.js";
import { createMusicStateMachine } from "./musicState.js";
import { makeImpulse, makeNoiseBuffer } from "./impulse.js";
import { bedLayer, noiseLayer, toneLayer } from "./render.js";
import { createSpatialSource } from "./spatial.js";
import type { AudioKit, HysteresisOptions, KitOptions, PlayOptions, VoiceSpec } from "./types.js";
import type { SpatialSource } from "./spatial.js";

const clamp01 = (value: number): number => Math.max(0, Math.min(1, value));

/** 状态机缺省滞后窗口：未在配置里登记时使用。 */
const DEFAULT_HYSTERESIS: HysteresisOptions = {
  enterHoldSeconds: 1,
  exitHoldSeconds: 1.5,
  cooldownSeconds: 0.5,
};

/**
 * 音色声明的静态校验。
 * 这些错误如果拖到运行时，表现只是“某一声没响”，很难定位，所以在建 kit 时就抛。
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
      if (layer.kind !== "bed" && !(layer.gain > 0)) {
        throw new Error(`voice ${voice.id} 有层的 gain 不合法`);
      }
    }
  }
}

export function createAudioKit(ctx: BaseAudioContext, options: KitOptions): AudioKit {
  assertVoices(options.voices);

  const voices = new Map(options.voices.map((voice) => [voice.id, voice]));
  let volume = clamp01(options.volume ?? 0.7);

  // 总线：干声与混响并行送出，混响只补空间感，不淹掉瞬态。
  const master = ctx.createGain();
  master.gain.value = volume * 0.5;
  master.connect(ctx.destination);

  const dry = ctx.createGain();
  dry.gain.value = options.dryGain ?? 0.92;
  dry.connect(master);

  const reverbOptions = options.reverb === false ? null : (options.reverb ?? {});
  const convolver = reverbOptions ? ctx.createConvolver() : null;
  if (convolver && reverbOptions) {
    convolver.buffer = makeImpulse(ctx, reverbOptions.seconds ?? 0.45, reverbOptions.decay ?? 2.6);
    const wet = ctx.createGain();
    wet.gain.value = reverbOptions.wet ?? 0.34;
    convolver.connect(wet);
    wet.connect(master);
  }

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
      .catch(() => undefined);
  };

  const ready = Offline
    ? Promise.all(options.voices.map((voice) => bake(voice))).then(() => undefined)
    : Promise.resolve();

  /** buffers 尚未烘完时的实时兜底，避免开局前几枪静音。 */
  const fallback = (spec: VoiceSpec, playOptions: PlayOptions): void => {
    const shape = spec.fallback ?? { freq: 520, peak: 0.22 };
    const start = ctx.currentTime;
    const duration = shape.dur ?? 0.14;
    const gain = ctx.createGain();
    gain.gain.setValueAtTime((shape.peak ?? 0.22) * (playOptions.gain ?? 1), start);
    gain.gain.exponentialRampToValueAtTime(0.0001, start + duration);
    const osc = ctx.createOscillator();
    osc.type = shape.wave ?? "square";
    osc.frequency.value = shape.freq;
    osc.connect(gain);
    gain.connect(dry);
    osc.start(start);
    osc.stop(start + duration + 0.02);
  };

  let ambienceSource: AudioBufferSourceNode | null = null;
  let ambienceGain: GainNode | null = null;

  const ambience = (id: string | null): void => {
    if (ambienceSource) {
      // 已在播放时重复调用直接返回，避免叠出两层雨声。
      if (id !== null && ambienceSource.buffer === buffers.get(id)) return;
      const source = ambienceSource;
      const gain = ambienceGain;
      ambienceSource = null;
      ambienceGain = null;
      if (gain) gain.gain.setTargetAtTime(0.0001, ctx.currentTime, 0.35);
      if (typeof setTimeout === "function") {
        setTimeout(() => {
          try {
            source.stop();
          } catch {
            /* 已停止 */
          }
        }, 1400);
      }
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
    gain.connect(master);
    gain.gain.setTargetAtTime(spec.loop.gain, ctx.currentTime, spec.loop.fadeIn ?? 0.8);
    source.start();
    ambienceSource = source;
    ambienceGain = gain;
  };

  const play = (id: string, playOptions: PlayOptions = {}): void => {
    const buffer = buffers.get(id);
    const spec = voices.get(id);
    if (!buffer) {
      if (spec) fallback(spec, playOptions);
      return;
    }
    const source = ctx.createBufferSource();
    source.buffer = buffer;
    source.playbackRate.value = (playOptions.rate ?? 1) * (0.94 + Math.random() * 0.12);
    const gain = ctx.createGain();
    gain.gain.value = playOptions.gain ?? 1;
    const pan = ctx.createStereoPanner();
    pan.pan.value = Math.max(-1, Math.min(1, playOptions.pan ?? 0));
    source.connect(gain);
    gain.connect(pan);
    pan.connect(dry);
    if (convolver && !playOptions.dryOnly) pan.connect(convolver);
    source.start();
  };

  // 子系统：Clip 通道与音乐播放器构造期不碰音频节点；PannerNode 延后到
  // 首次取用再建，避免无 Panner 能力的宿主（测试 fake context）构造即抛。
  const clips = createClipChannel(ctx, dry, options.clips);

  // 音乐独立总线：音乐与 SFX 并行送出，音乐增益可在不压总音量的前提下
  // 给枪声、脚步等瞬态音效留出余量。
  const musicBus = ctx.createGain();
  musicBus.gain.value = options.music?.musicGain ?? 0.8;
  musicBus.connect(dry);

  // 侧链 ducking：SFX 干声电平作为侧链信号驱动压缩器，瞬态响起时自动压底音乐。
  // 压缩器只串在音乐信号链上；SFX 接到压缩器的侧链端口，不进压缩器输出。
  let duckCompressor: DynamicsCompressorNode | null = null;
  const ducking = options.music?.ducking;
  if (ducking) {
    duckCompressor = ctx.createDynamicsCompressor();
    duckCompressor.threshold.value = -Math.abs(ducking.threshold ?? 12);
    duckCompressor.knee.value = 18;
    // 目标压到 duckGain 比例：比率 = 输出衰减 / 输入衰减，由 duckGain 反推。
    const duckGain = clamp01(ducking.duckGain ?? 0.45);
    duckCompressor.ratio.value = 1 / Math.max(0.1, duckGain);
    duckCompressor.attack.value = Math.max(0.001, ducking.attackSeconds ?? 0.02);
    duckCompressor.release.value = Math.max(0.02, ducking.releaseSeconds ?? 0.28);
    musicBus.disconnect();
    musicBus.connect(duckCompressor);
    duckCompressor.connect(dry);
    // 侧链信号：SFX 干声电平送入压缩器侧链端口。
    dry.connect(duckCompressor);
  }

  const music = createMusicPlayer(ctx, {
    output: musicBus,
    clips,
    crossfade: options.music?.crossfade,
  });
  const musicState = createMusicStateMachine(options.music?.hysteresis ?? DEFAULT_HYSTERESIS);

  let spatialSource: SpatialSource | undefined;
  const spatial = (): SpatialSource => {
    if (!spatialSource) {
      spatialSource = createSpatialSource(ctx, options.spatial);
      spatialSource.connect(dry);
    }
    return spatialSource;
  };

  return {
    ready,
    has: (id) => voices.has(id),
    play,
    ambience,
    setVolume(value) {
      volume = clamp01(value);
      master.gain.value = volume * 0.5;
    },
    dispose() {
      ambience(null);
      music.dispose();
      clips.dispose();
      spatialSource?.disconnect();
      buffers.clear();
      if (duckCompressor) duckCompressor.disconnect();
      musicBus.disconnect();
      dry.disconnect();
      if (convolver) convolver.disconnect();
      master.disconnect();
    },
    clips,
    music,
    musicState,
    get spatial() {
      return spatial();
    },
  };
}

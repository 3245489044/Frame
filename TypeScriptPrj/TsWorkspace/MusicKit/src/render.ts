/**
 * 曲目渲染：把 track + library 变成"每条 stem 一段立体声 Float32Array"（L,R 交错）。
 *
 * 渲染长度是整小节，尾部多留混响/长音的空间再折回头部，所以产出的缓冲区
 * 天然是**无缝循环**的：运行时只需要 `source.loop = true`。
 *
 * 立体声的构成（不是把单声道复制两遍）：
 * 1. 乐器层：`voice.stack` 里的叠层各自失谐、各偏一侧（`sampler.ts`）；
 * 2. 混响层：左右各跑一条梳状/全通（延迟相差 0.7ms 级），尾巴不相关；
 * 3. 打击层：居中，但它的混响尾巴同样参与上面的去相关。
 */

import {
  dbToGain,
  foldTailStereo,
  measureStereo,
  peakOf,
  removeDcStereo,
  reverbWet,
  shelfCut,
  widenStereo,
} from "./post.js";
import { barSeconds, expandStem } from "./sequence.js";
import { renderNotesStereo } from "./synth.js";
import type { MusicLibrary, MusicTrack, RenderResult, StemStat } from "./types.js";

export const DEFAULT_SAMPLE_RATE = 48000;
/** 产物声道数：烘焙、试听、运行时三处必须一致。 */
export const CHANNELS = 2;

export interface RenderOptions {
  sampleRate?: number;
  /** 是否做尾部折叠（关掉只用于调试"循环点到底在哪"）。 */
  fold?: boolean;
}

export function trackLoopSeconds(track: MusicTrack): number {
  return track.bars * barSeconds(track);
}

export function renderTrack(
  track: MusicTrack,
  library: MusicLibrary,
  options: RenderOptions = {},
): RenderResult {
  const sampleRate = Math.max(8000, Math.round(options.sampleRate ?? DEFAULT_SAMPLE_RATE));
  const fold = options.fold ?? true;
  const loopSeconds = trackLoopSeconds(track);
  const length = Math.max(1, Math.round(loopSeconds * sampleRate));

  const reverb = track.reverb ?? null;
  const tailSeconds = fold ? Math.max(reverb ? reverb.seconds : 0, 0.05) : 0;
  const tailSamples = Math.round(tailSeconds * sampleRate);
  const frames = length + tailSamples;

  const stems: Record<string, Float32Array> = {};
  const stemNotes: Record<string, ReturnType<typeof expandStem>> = {};
  const kickTimes: number[] = [];
  const tonal: Record<string, boolean> = {};

  for (const stem of track.stems) {
    const notes = expandStem(track, stem, library);
    stemNotes[stem.id] = notes;
    let tonalStem = false;
    for (const note of notes) {
      const instrument = library.voices[note.voiceId]?.instrument ?? "";
      if (instrument === "kick") kickTimes.push(note.start);
      if (instrument === "bass" || instrument === "pad" || instrument === "pluck" || instrument === "bell") {
        tonalStem = true;
      }
    }
    tonal[stem.id] = tonalStem;
  }

  // 侧链包络只算一次：底鼓触发后 5ms 压到底、150ms 内指数恢复。
  const sidechain = track.sidechain === null ? null : (track.sidechain ?? { depthDb: 3.5 });
  const duck =
    sidechain && sidechain.depthDb > 0 && kickTimes.length > 0
      ? buildDuck(frames, sampleRate, kickTimes, sidechain.depthDb)
      : null;

  for (const stem of track.stems) {
    const left = new Float32Array(frames);
    const right = new Float32Array(frames);
    renderNotesStereo({ left, right }, sampleRate, library.voices, stemNotes[stem.id] ?? [], stem.gain ?? 1);

    if (reverb && reverb.wet > 0) {
      const wetL = reverbWet(left, sampleRate, reverb.decay, 0);
      const wetR = reverbWet(right, sampleRate, reverb.decay, 1);
      for (let i = 0; i < frames; i++) {
        left[i] = left[i]! + wetL[i]! * reverb.wet;
        right[i] = right[i]! + wetR[i]! * reverb.wet;
      }
    }

    // 侧链不在这里做：归一化是按"混音总和峰值"算的，如果先压再归一，
    // 被压掉的峰值会被整体增益补回来，等于没压。放到归一之后（见下）。

    const interleaved = new Float32Array(frames * CHANNELS);
    for (let i = 0; i < frames; i++) {
      interleaved[i * CHANNELS] = left[i]!;
      interleaved[i * CHANNELS + 1] = right[i]!;
    }

    const buffer = fold
      ? foldTailStereo(interleaved, length, CHANNELS)
      : interleaved.subarray(0, length * CHANNELS);
    removeDcStereo(buffer, CHANNELS);

    const width = track.width === null ? null : (track.width ?? { sideGainDb: 3, sideHighpass: 140 });
    if (width && width.sideGainDb !== 0) {
      widenStereo(buffer, sampleRate, width.sideGainDb, width.sideHighpass, CHANNELS);
    }

    if (track.tone) {
      shelfCut(buffer, sampleRate, track.tone.shelfDb, track.tone.shelfHz, CHANNELS);
    }

    stems[stem.id] = buffer;
  }

  // 归一化在混音总和上做：保持作者写下的层间比例，只把整体电平抬到目标。
  const normalize = track.normalize ?? { mode: "peak" as const, targetDb: -1 };
  const gain = normalizeGain(stems, normalize.mode, normalize.targetDb);
  if (gain !== 1) {
    for (const buffer of Object.values(stems)) {
      for (let i = 0; i < buffer.length; i++) buffer[i] = buffer[i]! * gain;
    }
  }

  // 侧链放在归一化之后：只压"有音高"的层（鼓被自己压没有意义，镲片会听成抽气）。
  // 放在归一前会被"按混音峰值缩放"这一步补回去，等于没压——这是上一版的真 bug。
  if (duck) {
    for (const [id, buffer] of Object.entries(stems)) {
      if (!tonal[id]) continue;
      const count = Math.min(frames, Math.floor(buffer.length / CHANNELS));
      for (let frame = 0; frame < count; frame++) {
        const gainAtFrame = duck[frame]!;
        if (gainAtFrame === 1) continue;
        buffer[frame * CHANNELS] = buffer[frame * CHANNELS]! * gainAtFrame;
        buffer[frame * CHANNELS + 1] = buffer[frame * CHANNELS + 1]! * gainAtFrame;
      }
    }
  }

  const stats: Record<string, StemStat> = {};
  for (const [id, buffer] of Object.entries(stems)) {
    stats[id] = measureStereo(id, buffer, sampleRate, CHANNELS);
  }

  return {
    trackId: track.id,
    sampleRate,
    length,
    channels: CHANNELS,
    loopSeconds,
    stems,
    stats,
  };
}

/**
 * 侧链包络：每次底鼓后 5ms 压到目标，150ms 指数恢复；多次触发取更深的那个。
 * 返回逐帧增益（1 = 不压）。
 */
function buildDuck(
  frames: number,
  sampleRate: number,
  times: readonly number[],
  depthDb: number,
): Float32Array {
  const duck = new Float32Array(frames).fill(1);
  const floor = dbToGain(-Math.abs(depthDb));
  const attack = Math.max(1, Math.round(0.005 * sampleRate));
  const release = Math.max(1, Math.round(0.15 * sampleRate));
  const span = attack + release;

  for (const time of times) {
    const start = Math.round(time * sampleRate);
    if (start < 0 || start >= frames) continue;
    const count = Math.min(span, frames - start);
    for (let i = 0; i < count; i++) {
      const shape = i < attack ? i / attack : Math.exp(-(i - attack) / (release / 3));
      const gain = 1 - (1 - floor) * shape;
      const index = start + i;
      if (gain < duck[index]!) duck[index] = gain;
    }
  }
  return duck;
}

/**
 * 归一增益：对"混音总和"取峰值或 RMS，返回同一个缩放系数。
 * 逐层单独归一会破坏作者写下的层间关系（打击层被压扁），所以只算一个系数。
 */
function normalizeGain(
  stems: Record<string, Float32Array>,
  mode: "peak" | "rms",
  targetDb: number,
): number {
  const buffers = Object.values(stems);
  if (buffers.length === 0) return 1;
  const length = Math.max(...buffers.map((buffer) => buffer.length));
  const mix = new Float32Array(length);
  for (const buffer of buffers) {
    for (let i = 0; i < buffer.length; i++) mix[i] = mix[i]! + buffer[i]!;
  }
  if (mode === "peak") {
    const peak = peakOf(mix);
    return peak > 1e-9 ? dbToGain(targetDb) / peak : 1;
  }
  let sum = 0;
  for (let i = 0; i < mix.length; i++) sum += mix[i]! * mix[i]!;
  const rms = Math.sqrt(sum / Math.max(1, mix.length));
  return rms > 1e-9 ? dbToGain(targetDb) / rms : 1;
}

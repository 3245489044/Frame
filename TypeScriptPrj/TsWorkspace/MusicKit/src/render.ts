/**
 * 曲目渲染：把 track + library 变成"每条 stem 一段 Float32Array"。
 *
 * 渲染长度是整小节，尾部多留混响/长音的空间再折回头部，所以产出的缓冲区
 * 天然是**无缝循环**的：运行时只需要 `source.loop = true`。
 */

import {
  dbToGain,
  foldTail,
  measureStem,
  peakOf,
  removeDc,
  reverbWet,
} from "./post.js";
import { barSeconds, expandStem } from "./sequence.js";
import { renderNotes } from "./synth.js";
import type { MusicLibrary, MusicTrack, RenderResult, StemStat } from "./types.js";

export const DEFAULT_SAMPLE_RATE = 48000;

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

  const stems: Record<string, Float32Array> = {};

  for (const stem of track.stems) {
    const raw = new Float32Array(length + tailSamples);
    const notes = expandStem(track, stem, library);
    renderNotes(raw, sampleRate, library.voices, notes, stem.gain ?? 1);

    if (reverb && reverb.wet > 0) {
      const wet = reverbWet(raw, sampleRate, reverb.decay);
      const wetGain = reverb.wet;
      for (let i = 0; i < raw.length; i++) raw[i] = raw[i]! + wet[i]! * wetGain;
    }

    const buffer = fold ? foldTail(raw, length) : raw.subarray(0, length);
    removeDc(buffer);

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

  const stats: Record<string, StemStat> = {};
  for (const [id, buffer] of Object.entries(stems)) {
    stats[id] = measureStem(id, buffer, sampleRate);
  }

  return {
    trackId: track.id,
    sampleRate,
    length,
    loopSeconds,
    stems,
    stats,
  };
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

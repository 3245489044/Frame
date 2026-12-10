/**
 * 音符合成：把一个 ScheduledNote 叠加进缓冲区。
 *
 * 全部是纯算术：相位累加 + ADSR + 单极点滤波 + 确定性噪声。没有 WebAudio、
 * 没有 DOM，所以同一份代码可以在 Node 的烘焙器里跑，也可以在浏览器里做试听，
 * 两条路径的样本完全一致——这正是"烘焙即真相"的前提。
 *
 * 每个音符先渲染到临时区并**归一到峰值 1**，再乘音色增益与力度。理由：
 * 带通噪声（鼓/镲）经过滤波后能量天然比三角波低十几 dB，不归一的话
 * "gain 1.0 的鼓"会被"gain 0.85 的贝斯"完全盖住，配方里的数字就失去可比性。
 */

import { createRng } from "./rng.js";
import { addSampledNote, type StereoBuffer } from "./sampler.js";
import { midiToHz } from "./scale.js";
import type { MusicVoice, ScheduledNote, Wave } from "./types.js";

const TAU = Math.PI * 2;
/** 归一封顶：避免把几乎无声的音符放大成噪声。 */
const MAX_NOTE_GAIN = 8;

function waveAt(wave: Wave, phase: number): number {
  switch (wave) {
    case "sine":
      return Math.sin(TAU * phase);
    case "triangle":
      // -1..1，比 sine 多一点奇次谐波，适合 pad/bass
      return 1 - 4 * Math.abs(phase - 0.5);
    case "saw":
      return 2 * phase - 1;
    case "square":
      return phase < 0.5 ? 1 : -1;
  }
}

function onePoleCoef(hz: number, sampleRate: number): number {
  const fc = Math.max(10, Math.min(sampleRate * 0.45, hz));
  return 1 - Math.exp((-TAU * fc) / sampleRate);
}

/** 按 envelope 采样 ADSR：body 之外是 release。 */
function envelopeAt(
  index: number,
  body: number,
  attack: number,
  decay: number,
  sustain: number,
  release: number,
): number {
  if (index < attack) return index / attack;
  if (index < attack + decay) return 1 - (1 - sustain) * ((index - attack) / decay);
  if (index < body) return sustain;
  return sustain * Math.max(0, 1 - (index - body) / release);
}

/** 把一条音符叠加进 out。 */
export function renderNote(
  out: Float32Array,
  sampleRate: number,
  voice: MusicVoice,
  note: ScheduledNote,
  gainScale = 1,
): void {
  const start = Math.round(note.start * sampleRate);
  if (start >= out.length) return;

  const env = voice.envelope;
  const body = Math.max(1, Math.round(note.duration * sampleRate));
  const release = Math.max(1, Math.round(env.release * sampleRate));
  const total = Math.min(body + release, out.length - start);
  if (total <= 0) return;

  const velocity = Math.max(0, Math.min(1, note.velocity));
  const amp = (voice.gain ?? 1) * velocity * gainScale;
  if (amp <= 0) return;

  const rng = createRng(`note:${note.seed}`);
  const scratch = new Float32Array(total);

  if (voice.noise) {
    fillNoise(scratch, sampleRate, voice, rng);
  } else {
    fillTone(scratch, sampleRate, voice, note, body, attackOf(env.attack, sampleRate), decayOf(env.decay, sampleRate), rng);
  }

  let peak = 0;
  for (let i = 0; i < total; i++) {
    const value = Math.abs(scratch[i]!);
    if (value > peak) peak = value;
  }
  if (peak < 1e-7) return;

  const norm = Math.min(MAX_NOTE_GAIN, 1 / peak) * amp;
  for (let i = 0; i < total; i++) out[start + i] = out[start + i]! + scratch[i]! * norm;
}

function attackOf(seconds: number, sampleRate: number): number {
  return Math.max(1, Math.round(seconds * sampleRate));
}

function decayOf(seconds: number, sampleRate: number): number {
  return Math.max(1, Math.round(seconds * sampleRate));
}

function fillNoise(
  target: Float32Array,
  sampleRate: number,
  voice: MusicVoice,
  rng: ReturnType<typeof createRng>,
): void {
  const spec = voice.noise!;
  const decaySamples = Math.max(1, spec.decay * sampleRate);
  // 噪声同样要有起振时间：直接从白噪起跳会在循环点/每个音符头留下台阶（实测 0.117）。
  const attackSamples = Math.max(1, Math.round(voice.envelope.attack * sampleRate));

  // 二阶带通（RBJ）。之前用"两个单极点相减"凑带通，本质是"2.3kHz 以上全放行 +
  // 顶端只做 6dB/oct 轻压"，8–16kHz 的嘶声一点没滤掉——这就是镲片刺耳的原因。
  const q = Math.max(0.3, Math.min(12, spec.bandQ ?? 1));
  const f0 = Math.max(40, Math.min(sampleRate * 0.45, spec.bandHz));
  const w0 = (TAU * f0) / sampleRate;
  const cos = Math.cos(w0);
  const alpha = Math.sin(w0) / (2 * q);
  const a0 = 1 + alpha;
  const b0 = alpha / a0;
  const b2 = -alpha / a0;
  const a1 = (-2 * cos) / a0;
  const a2 = (1 - alpha) / a0;

  let x1 = 0;
  let x2 = 0;
  let y1 = 0;
  let y2 = 0;
  const length = Math.min(target.length, Math.round(decaySamples * 5));
  for (let i = 0; i < length; i++) {
    const white = rng.signed();
    const y0 = b0 * white + b2 * x2 - a1 * y1 - a2 * y2;
    x2 = x1;
    x1 = white;
    y2 = y1;
    y1 = y0;
    const envelope = Math.min(1, i / attackSamples) * Math.exp(-i / decaySamples);
    target[i] = y0 * envelope;
  }
}

function fillTone(
  target: Float32Array,
  sampleRate: number,
  voice: MusicVoice,
  note: ScheduledNote,
  body: number,
  attack: number,
  decay: number,
  rng: ReturnType<typeof createRng>,
): void {
  const env = voice.envelope;
  const sustain = Math.max(0, Math.min(1, env.sustain));
  const release = Math.max(1, Math.round(env.release * sampleRate));
  const detune = (voice.detune ?? 0) + (voice.humanizeCents ? rng.signed() * voice.humanizeCents : 0);
  const freq = midiToHz(note.midi + detune / 100);
  const phaseStep = freq / sampleRate;
  const harmonics = Math.max(1, Math.floor(voice.harmonics ?? 1));
  const filter = voice.filter;

  let phase = 0;
  let low = 0;
  let high = 0;
  let coef = 0;

  for (let i = 0; i < target.length; i++) {
    const envelope = envelopeAt(i, body, attack, decay, sustain, release);
    if (envelope <= 0) continue;

    phase += phaseStep;
    const wrapped = phase - Math.floor(phase);

    let sample: number;
    if (harmonics === 1) {
      sample = waveAt(voice.wave ?? 'sine', wrapped);
    } else {
      let sum = 0;
      let norm = 0;
      for (let k = 1; k <= harmonics; k++) {
        sum += Math.sin(TAU * wrapped * k) / k;
        norm += 1 / k;
      }
      sample = sum / norm;
    }

    if (filter) {
      if (i % 32 === 0) {
        const fc = filter.freq * (1 + (filter.env ?? 0) * envelope);
        coef = onePoleCoef(fc, sampleRate);
      }
      if (filter.type === "low") {
        low += (sample - low) * coef;
        sample = low;
      } else {
        high += (sample - high) * coef;
        sample -= high;
      }
    }

    target[i] = sample * envelope;
  }
}

/** 批量渲染一条事件表。 */
export function renderNotes(
  out: Float32Array,
  sampleRate: number,
  voices: Record<string, MusicVoice>,
  notes: readonly ScheduledNote[],
  gainScale = 1,
): void {
  for (const note of notes) {
    const voice = voices[note.voiceId];
    if (!voice) continue;
    renderNote(out, sampleRate, voice, note, gainScale);
  }
}

/**
 * 批量渲染到立体声：有 `instrument` 的音色走采样器（自带声像与叠层宽度），
 * 没有的走旧振荡器路径，居中并等量写进左右（结果与旧单声道完全一致）。
 */
export function renderNotesStereo(
  out: StereoBuffer,
  sampleRate: number,
  voices: Record<string, MusicVoice>,
  notes: readonly ScheduledNote[],
  gainScale = 1,
): void {
  const mono = new Float32Array(out.left.length);
  for (const note of notes) {
    const voice = voices[note.voiceId];
    if (!voice) continue;
    if (voice.instrument && addSampledNote(out, sampleRate, voice, note, gainScale)) continue;

    mono.fill(0);
    renderNote(mono, sampleRate, voice, note, gainScale);
    for (let i = 0; i < mono.length; i++) {
      const value = mono[i]!;
      if (value === 0) continue;
      out.left[i] = out.left[i]! + value;
      out.right[i] = out.right[i]! + value;
    }
  }
}

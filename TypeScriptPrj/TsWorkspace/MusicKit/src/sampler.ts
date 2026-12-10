/**
 * 采样器：把 `instruments.ts` 烘出的 one-shot 按音高变速播放。
 *
 * 这一层负责"演奏"，而不只是"变调"：
 * 1. **音区**：按音符取最近的 one-shot（每 ±12 半音一个区），跨八度不会变花栗鼠；
 * 2. **表情**：长音自动加颤音（5.2Hz、6 音分、0.3s 淡入），短音只给一点；
 * 3. **力度→音色**：力度越低越暗（一阶低通 1.2k–10k），不是单纯改音量；
 * 4. **人性化**：±5ms 的起音抖动（确定性），机械化"齐奏"就散了；
 * 5. **宽度**：`stack` 叠层各自失谐 + 声像 + Haas 延迟，左右内容真的不同。
 */

import { getBank } from "./instruments.js";
import { createRng } from "./rng.js";
import type { MusicVoice, ScheduledNote, StackVoice } from "./types.js";

const TAU = Math.PI * 2;
const CENTER: readonly StackVoice[] = [{ detuneCents: 0, pan: 0, gain: 1 }];

export interface StereoBuffer {
  left: Float32Array;
  right: Float32Array;
}

/** 把一条音符叠加进立体声缓冲；乐器不存在时返回 false（调用方回落合成器）。 */
export function addSampledNote(
  out: StereoBuffer,
  sampleRate: number,
  voice: MusicVoice,
  note: ScheduledNote,
  gainScale: number,
): boolean {
  if (!voice.instrument) return false;
  const velocity = Math.max(0, Math.min(1, note.velocity));
  // 力度分层：同一条旋律强拍用 hard（亮）、弱拍用 soft（暗），
  // 这是"有表情"的底层前提——只有音量变化的话，听感还是机械的。
  const bank = getBank(voice.instrument, sampleRate, note.midi, velocity >= 0.7 ? "hard" : "soft");
  if (!bank) return false;

  const env = voice.envelope;
  const rng = createRng(`sample:${note.seed}`);
  // 起音抖动：±5ms。真乐手不会每一拍都落在同一个采样点上。
  const jitter = Math.round(rng.signed() * 0.005 * sampleRate);
  const start = Math.max(0, Math.round(note.start * sampleRate) + jitter);
  if (start >= out.left.length) return true;

  const body = Math.max(1, Math.round(note.duration * sampleRate));
  const attack = Math.max(1, Math.round(env.attack * sampleRate));
  const decay = Math.max(1, Math.round(env.decay * sampleRate));
  const release = Math.max(1, Math.round(env.release * sampleRate));
  const sustain = Math.max(0, Math.min(1, env.sustain));
  const total = Math.min(body + release, out.left.length - start);
  if (total <= 0) return true;

  const amp = (voice.gain ?? 1) * velocity * gainScale;
  if (amp <= 0) return true;

  // 力度→音色：弱奏暗、强奏亮。一阶低通足够，别把采样磨平。
  const cutoff = 1200 + 9000 * Math.pow(velocity, 1.4);
  const lpCoef = 1 - Math.exp((-TAU * Math.min(cutoff, sampleRate * 0.45)) / sampleRate);
  // 颤音：只在撑得住的长音上出现，短促音加颤音会变成"羊叫"。
  // 深度由音色决定：和弦/铺底给 2 音分以内，独奏旋律才给 5–6。
  const vibratoMax = voice.vibratoCents ?? 6;
  const vibratoCents =
    vibratoMax <= 0 ? 0 : note.duration >= 0.7 ? vibratoMax : Math.min(vibratoMax, 2.5);

  const spread = voice.humanizeCents ? rng.signed() * voice.humanizeCents : 0;
  const stack = voice.stack && voice.stack.length > 0 ? voice.stack : CENTER;
  const source = bank.data;
  const sourceRate = bank.sampleRate / sampleRate;

  for (const layer of stack) {
    const cents = (voice.detune ?? 0) + spread + layer.detuneCents;
    const baseStep = Math.pow(2, (note.midi - bank.baseMidi + cents / 100) / 12) * sourceRate;
    const pan = Math.max(-1, Math.min(1, layer.pan));
    const theta = ((pan + 1) * Math.PI) / 4;
    const gL = Math.cos(theta) * layer.gain * amp;
    const gR = Math.sin(theta) * layer.gain * amp;
    // Haas 延迟：把这一层整体后移几毫秒，左右就不只是"音量不同"了
    const offset = Math.round(((layer.delayMs ?? 0) / 1000) * sampleRate);
    if (start + offset >= out.left.length) continue;
    const layerTotal = Math.min(total - offset, out.left.length - start - offset);
    if (layerTotal <= 0) continue;

    let position = 0;
    let low = 0;
    for (let i = 0; i < layerTotal; i++) {
      const index = position | 0;
      if (index >= source.length - 1) break;
      const frac = position - index;
      const raw = source[index]! * (1 - frac) + source[index + 1]! * frac;

      low += (raw - low) * lpCoef;
      const sample = low;

      if (vibratoCents > 0) {
        const t = i / sampleRate;
        const fadeIn = Math.min(1, t / 0.3);
        position += baseStep * (1 + (vibratoCents / 1200) * fadeIn * Math.sin(TAU * 5.2 * t));
      } else {
        position += baseStep;
      }

      const level = envelopeAt(i, body, attack, decay, sustain, release);
      if (level <= 0) continue;
      const value = sample * level;
      out.left[start + offset + i] = out.left[start + offset + i]! + value * gL;
      out.right[start + offset + i] = out.right[start + offset + i]! + value * gR;
    }
  }

  return true;
}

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

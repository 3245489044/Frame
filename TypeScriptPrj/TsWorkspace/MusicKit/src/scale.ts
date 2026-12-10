/**
 * 调式与音高：把"音级度数"解析成频率。
 *
 * 这一层是 MusicKit 与 SFX 合成器最本质的区别：AudioKit 的层写死 Hz，
 * 只能描述"这一枪多低"；音乐需要"这个音在什么调上"，否则换调就要改全部数据。
 */

import type { ScaleName } from "./types.js";

const SCALES: Record<ScaleName, readonly number[]> = {
  minorPentatonic: [0, 3, 5, 7, 10],
  minor: [0, 2, 3, 5, 7, 8, 10],
  major: [0, 2, 4, 5, 7, 9, 11],
  dorian: [0, 2, 3, 5, 7, 9, 10],
  phrygian: [0, 1, 3, 5, 7, 8, 10],
};

export const SCALE_NAMES = Object.keys(SCALES) as ScaleName[];

export function scaleSteps(scale: ScaleName): readonly number[] {
  return SCALES[scale];
}

/** MIDI → Hz（A4 = 69 = 440Hz）。 */
export function midiToHz(midi: number): number {
  return 440 * Math.pow(2, (midi - 69) / 12);
}

/**
 * 音级 → MIDI。degree 0 = 主音，1 = 音阶第二个音……；负数与超过音阶长度
 * 的度数自动跨八度（degree 7 在七声调式中就是高八度的主音）。
 */
export function degreeToMidi(root: number, scale: ScaleName, degree: number): number {
  const steps = SCALES[scale];
  const n = steps.length;
  const index = ((degree % n) + n) % n;
  const octave = Math.floor(degree / n);
  return root + steps[index]! + 12 * octave;
}

/** 某调式在给定八度范围内的全部音高，用于门禁判断"音外音"。 */
export function scalePitches(root: number, scale: ScaleName, octaves = 3): number[] {
  const out: number[] = [];
  for (let octave = 0; octave < octaves; octave++) {
    for (const step of SCALES[scale]) out.push(root + step + 12 * octave);
  }
  return out;
}

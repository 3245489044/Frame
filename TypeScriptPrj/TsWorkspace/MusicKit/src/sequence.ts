/**
 * 序列器：把 track/pattern 展开成"第几秒、哪个音、多响、多久"的事件表。
 *
 * 纯函数、不碰采样，因此可以在 Node 里单测、在浏览器里预听。
 * 随机只走命名流（`track:stem:pattern:小节`），保证：
 * 1. 同配方同种子 → 同事件表；
 * 2. 新增一个小节不会改变其它小节的序列。
 */

import { createChannelRng } from "./rng.js";
import { degreeToMidi } from "./scale.js";
import type {
  MusicLibrary,
  MusicTrack,
  Pattern,
  ScheduledNote,
  StemSpec,
} from "./types.js";

export function barSeconds(track: Pick<MusicTrack, "bpm" | "beatsPerBar">): number {
  return (track.beatsPerBar * 60) / track.bpm;
}

/**
 * 摇摆的"层权重"：同一首曲子只该有一个摇摆量，各层按自己的功能分到不同比例。
 *
 * 上一版只给镲片加 swing，贝斯和旋律还在死网格上——鼓在摇、贝斯在正拍，
 * 听感就是"各弹各的"。真正的律动是整套乐队的重心一起往后挪：
 * 鼓最明显、旋律次之、长音几乎不需要（长音的起音本来就不在反拍上）。
 */
const SWING_WEIGHT: Record<string, number> = {
  rhythm: 1,
  melody: 0.7,
  push: 0.7,
  bed: 0.5,
  pad: 0,
};

export function expandStem(
  track: MusicTrack,
  stem: StemSpec,
  library: MusicLibrary,
): ScheduledNote[] {
  const bar = barSeconds(track);
  const notes: ScheduledNote[] = [];
  const rootSeed = track.id;
  const groove = Math.min(0.5, Math.max(0, track.groove?.swing ?? 0));

  for (const ref of stem.patterns) {
    const pattern = library.patterns[ref.pattern];
    if (!pattern) continue;
    const patternBars = Math.max(1, pattern.bars ?? 1);
    const stepSeconds = bar / pattern.division;
    const stepSpan = pattern.division * patternBars;
    const shift = pattern.shift ?? 0;
    // 层内可以再补一点（`pattern.swing`），但主摇摆来自 track.groove，全曲共享一个数。
    const swing = Math.min(0.5, Math.max(0, (pattern.swing ?? 0) + groove * (SWING_WEIGHT[stem.id] ?? 0.5)));
    const transpose = ref.transpose ?? 0;
    const refGain = ref.gain ?? 1;

    for (let startBar = ref.from; startBar + patternBars <= ref.to; startBar += patternBars) {
      const repeat = (startBar - ref.from) / patternBars;
      const offsetSeconds = startBar * bar;
      const rng = createChannelRng(rootSeed, `${stem.id}:${pattern.id}:${startBar}`);

      for (const event of pattern.steps) {
        const probability = event.prob ?? 1;
        if (probability < 1 && rng.next() > probability) continue;
        if (event.step < 0 || event.step >= stepSpan) continue;

        const midi =
          (event.midi ?? degreeToMidi(track.key.root, track.key.scale, (event.degree ?? 0) + transpose)) +
          (event.octave ?? 0) * 12;
        const shiftedStep = ((event.step + shift * repeat) % stepSpan + stepSpan) % stepSpan;
        // 摇摆：奇数步往后推，落点仍在同一小节内（末步的推挤会被下一步的第一拍吸收）。
        const swingOffset = swing > 0 && shiftedStep % 2 === 1 ? swing : 0;
        notes.push({
          start: offsetSeconds + (shiftedStep + swingOffset) * stepSeconds,
          duration: Math.max(stepSeconds * 0.25, (event.len ?? 1) * stepSeconds),
          midi,
          velocity: clamp01(event.vel ?? 0.8) * refGain,
          voiceId: pattern.voice,
          seed: `${stem.id}:${pattern.id}:${startBar}:${event.step}`,
        });
      }
    }
  }

  notes.sort((a, b) => a.start - b.start || a.midi - b.midi);
  return notes;
}

/** 曲目总事件数，供预算门禁"这一轨是不是空的"使用。 */
export function countEvents(track: MusicTrack, library: MusicLibrary): number {
  return track.stems.reduce((sum, stem) => sum + expandStem(track, stem, library).length, 0);
}

function clamp01(value: number): number {
  return Math.max(0, Math.min(1, value));
}

/** pattern 的网格自检：越界步、未知 voice、division 非法都在构建期拦下。 */
export function patternIssues(pattern: Pattern): string[] {
  const issues: string[] = [];
  if (!(pattern.division > 0)) issues.push(`pattern "${pattern.id}" 的 division 必须大于 0`);
  const span = pattern.division * Math.max(1, pattern.bars ?? 1);
  for (const event of pattern.steps) {
    if (event.step < 0 || event.step >= span) {
      issues.push(`pattern "${pattern.id}" 有步号 ${event.step} 越界（0..${span - 1}）`);
    }
    if (event.prob !== undefined && !(event.prob >= 0 && event.prob <= 1)) {
      issues.push(`pattern "${pattern.id}" 有 prob 越界（必须 0..1）`);
    }
  }
  return issues;
}

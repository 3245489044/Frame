/**
 * 结构校验：配方自身是否自洽（引用的 pattern/voice 存在、区间没越界）。
 * 与 gates 的分工：这里看"单件合法"，gates 看"放在一起会不会难听/爆音"。
 */

import { SCALE_NAMES } from "./scale.js";
import type { MusicLibrary, MusicTrack } from "./types.js";

export function validateTrack(track: MusicTrack, library: MusicLibrary): string[] {
  const issues: string[] = [];
  const push = (message: string): void => void issues.push(message);

  if (track.schema !== "music-track/v1") push(`track "${track.id}" 的 schema 必须是 music-track/v1`);
  if (!(track.bpm > 0)) push(`track "${track.id}" 的 bpm 必须大于 0`);
  if (!Number.isInteger(track.bars) || track.bars <= 0) push(`track "${track.id}" 的 bars 必须是正整数`);
  if (!Number.isInteger(track.beatsPerBar) || track.beatsPerBar <= 0) {
    push(`track "${track.id}" 的 beatsPerBar 必须是正整数`);
  }
  if (!SCALE_NAMES.includes(track.key.scale)) {
    push(`track "${track.id}" 的 scale "${track.key.scale}" 不在 ${SCALE_NAMES.join("/")} 中`);
  }

  const stemIds = new Set<string>();
  for (const stem of track.stems) {
    if (stemIds.has(stem.id)) push(`track "${track.id}" 有重复的 stem id "${stem.id}"`);
    stemIds.add(stem.id);
    if (stem.patterns.length === 0) push(`stem "${stem.id}" 没有任何 pattern 引用`);

    for (const ref of stem.patterns) {
      const pattern = library.patterns[ref.pattern];
      if (!pattern) {
        push(`stem "${stem.id}" 引用了不存在的 pattern "${ref.pattern}"`);
        continue;
      }
      if (!library.voices[pattern.voice]) {
        push(`pattern "${pattern.id}" 引用了不存在的 voice "${pattern.voice}"`);
      }
      if (ref.from < 0 || ref.to > track.bars || ref.from >= ref.to) {
        push(
          `stem "${stem.id}" 的 pattern "${ref.pattern}" 区间 ${ref.from}..${ref.to} 非法（曲目共 ${track.bars} 小节）`,
        );
      }
      const span = Math.max(1, pattern.bars ?? 1);
      if ((ref.to - ref.from) % span !== 0) {
        push(
          `stem "${stem.id}" 的区间 ${ref.from}..${ref.to} 不是 pattern "${ref.pattern}" 长度 ${span} 小节的整数倍`,
        );
      }
    }
  }
  if (track.stems.length === 0) push(`track "${track.id}" 没有任何 stem`);

  if (track.reverb) {
    if (!(track.reverb.seconds > 0)) push(`track "${track.id}" 的 reverb.seconds 必须大于 0`);
    if (!(track.reverb.wet >= 0 && track.reverb.wet <= 1)) {
      push(`track "${track.id}" 的 reverb.wet 必须 0..1`);
    }
  }

  if (track.normalize) {
    if (track.normalize.mode !== "peak" && track.normalize.mode !== "rms") {
      push(`track "${track.id}" 的 normalize.mode 必须是 peak 或 rms`);
    }
    if (!(track.normalize.targetDb <= 0)) {
      push(`track "${track.id}" 的 normalize.targetDb 必须不大于 0（超过 0dBFS 会削波）`);
    }
  }

  return issues;
}

export function validateLibrary(library: MusicLibrary): string[] {
  const issues: string[] = [];
  for (const [id, pattern] of Object.entries(library.patterns)) {
    if (pattern.id !== id) issues.push(`pattern 键 "${id}" 与 id "${pattern.id}" 不一致`);
    if (!library.voices[pattern.voice]) {
      issues.push(`pattern "${id}" 引用了不存在的 voice "${pattern.voice}"`);
    }
    if (!(pattern.division > 0)) issues.push(`pattern "${id}" 的 division 必须大于 0`);
  }
  for (const [id, voice] of Object.entries(library.voices)) {
    if (voice.id !== id) issues.push(`voice 键 "${id}" 与 id "${voice.id}" 不一致`);
    if (!(voice.envelope.attack >= 0)) issues.push(`voice "${id}" 的 attack 不能为负`);
    if (!(voice.envelope.release >= 0)) issues.push(`voice "${id}" 的 release 不能为负`);
    if (voice.noise) {
      if (!(voice.noise.decay > 0)) issues.push(`voice "${id}" 的 noise.decay 必须大于 0`);
      if (!(voice.noise.bandHz > 0)) issues.push(`voice "${id}" 的 noise.bandHz 必须大于 0`);
    } else if (!(voice.envelope.attack > 0)) {
      // 有音高的音色必须从 0 起振，否则每个音符开头都会"咔"一下
      issues.push(`voice "${id}" 是非噪声音色，attack 必须大于 0`);
    }
  }
  return issues;
}

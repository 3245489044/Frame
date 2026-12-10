/**
 * 内容包 → 渲染输入的纯适配层。
 *
 * 构建脚本用文件系统读 JSON，浏览器用 `fetch`/静态导入读同一份 JSON；
 * 两边都需要把「voices.json + 曲目文件」拼成 `MusicLibrary`。
 * 这段逻辑属于框架（不碰 fs、不碰 DOM），所以放在包里而不是各自的调用点——
 * 否则构建期与运行期一旦对"库长什么样"理解不一致，运行时渲染出来的音就和烘焙的不是一首。
 */

import type { MusicLibrary, MusicTrack, MusicVoice, Pattern } from "./types.js";

/** 一份曲目文件（与 `src/content/music/tracks/*.json` 同构）。 */
export interface TrackDocument {
  track?: MusicTrack;
  patterns?: Pattern[];
}

export interface TrackBundle {
  track: MusicTrack;
  patterns: Pattern[];
}

function fail(message: string): never {
  throw new Error(`[music-kit] ${message}`);
}

/** 校验并取出曲目 + 乐句；形状不对直接抛错，不做"猜"。 */
export function readTrackBundle(document: unknown): TrackBundle {
  if (typeof document !== "object" || document === null) fail("曲目文件不是对象");
  const doc = document as TrackDocument;
  const track = doc.track;
  if (!track || typeof track !== "object") fail("曲目文件缺少 track 字段");
  if (typeof track.id !== "string" || track.id.length === 0) fail("track.id 非法");
  if (typeof track.bpm !== "number" || track.bpm <= 0) fail(`曲目 ${track.id} 的 bpm 非法`);
  if (!Array.isArray(track.stems) || track.stems.length === 0) fail(`曲目 ${track.id} 没有 stem`);
  if (!Array.isArray(doc.patterns) || doc.patterns.length === 0) fail(`曲目 ${track.id} 没有 pattern`);
  return { track, patterns: doc.patterns };
}

/** 音色表 + 本曲乐句 → 渲染用库。只收本曲乐句，避免跨曲隐式耦合。 */
export function buildLibrary(voicesDocument: unknown, patterns: readonly Pattern[]): MusicLibrary {
  if (typeof voicesDocument !== "object" || voicesDocument === null) fail("voices 文件不是对象");
  const list = (voicesDocument as { voices?: unknown }).voices;
  if (!Array.isArray(list) || list.length === 0) fail("voices 文件缺少 voices 列表");

  const voices: Record<string, MusicVoice> = {};
  for (const voice of list as MusicVoice[]) {
    if (typeof voice?.id !== "string" || voice.id.length === 0) fail("存在没有 id 的音色");
    voices[voice.id] = voice;
  }

  const byId: Record<string, Pattern> = {};
  for (const pattern of patterns) {
    if (byId[pattern.id]) fail(`pattern id 重复：${pattern.id}`);
    byId[pattern.id] = pattern;
  }

  return { voices, patterns: byId };
}

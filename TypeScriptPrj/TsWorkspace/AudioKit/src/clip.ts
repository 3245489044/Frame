/**
 * Clip 资产通道：解码后的采样缓冲缓存。
 *
 * 与合成室（VoiceSpec）正交：这里只负责"外部素材播不播"，不知道素材是什么
 * 枪/脚步。解码失败不抛错——调用方在 `play` 拿不到缓冲时自行落回合成音色，
 * 保证缺资产只是"不好听"，不是"静默无声"。
 */

import type { ClipPlayOptions } from "./types.js";

export interface ClipChannelOptions {
  /** 注入解码器，便于在无 WebAudio 的测试环境替换 `decodeAudioData`。 */
  decode?: (data: ArrayBuffer) => Promise<AudioBuffer>;
  /** 失败兜底日志出口；默认 console.warn。 */
  logger?: (message: string) => void;
}

export interface ClipChannel {
  has(id: string): boolean;
  /** 直接登记一段已解码缓冲（预载/测试入口）。 */
  register(id: string, buffer: AudioBuffer): void;
  /** 拉取并解码缓存；失败返回 false 并打日志，不 reject。 */
  load(id: string, url: string): Promise<boolean>;
  /** 释放一段缓冲（运行期合成曲目切走时回收，避免长局内存只涨不落）。 */
  release(id: string): boolean;
  play(id: string, options?: ClipPlayOptions): void;
  dispose(): void;
}

export function createClipChannel(
  ctx: BaseAudioContext,
  output: AudioNode,
  options: ClipChannelOptions = {},
): ClipChannel {
  const buffers = new Map<string, AudioBuffer>();
  const logger = options.logger ?? ((message: string) => console.warn(message));
  const decode =
    options.decode ??
    ((data: ArrayBuffer) => {
      if (!ctx.decodeAudioData) throw new Error("decodeAudioData 不可用");
      return ctx.decodeAudioData(data);
    });

  const play = (id: string, options: ClipPlayOptions = {}): void => {
    const buffer = buffers.get(id);
    if (!buffer) return;
    const source = ctx.createBufferSource();
    source.buffer = buffer;
    source.loop = options.loop ?? false;
    // 循环点必须在 start 之前设置，且 loopEnd 需要落在缓冲内、晚于 loopStart；
    // 烘焙曲目靠构建期的尾部折叠做到无缝，这里只负责把区间如实下发给浏览器。
    if (source.loop && options.loopEnd !== undefined && options.loopEnd > 0) {
      const end = Math.min(buffer.duration, options.loopEnd);
      const start = Math.max(0, Math.min(options.loopStart ?? 0, end - 0.01));
      if (end > start) {
        source.loopStart = start;
        source.loopEnd = end;
      }
    }
    source.playbackRate.value = options.rate ?? 1;
    const gain = ctx.createGain();
    gain.gain.value = options.gain ?? 1;
    source.connect(gain);
    // 允许调用方指定落点：音乐 stem 必须落在音乐总线上，否则既不受 ducking
    // 影响，也不受音乐增益约束（旧实现直接接干声，等于绕过了整条音乐链）。
    gain.connect(options.output ?? output);
    source.start(0, options.offset ?? 0);
  };

  return {
    has: (id) => buffers.has(id),
    register(id, buffer) {
      buffers.set(id, buffer);
    },
    async load(id, url) {
      try {
        const response = await fetch(url);
        if (!response.ok) throw new Error(`HTTP ${response.status}`);
        const data = await response.arrayBuffer();
        buffers.set(id, await decode(data));
        return true;
      } catch (error) {
        logger(`[audio-kit] clip "${id}" 加载失败，落回合成音色: ${String(error)}`);
        return false;
      }
    },
    play,
    release: (id) => buffers.delete(id),
    dispose() {
      buffers.clear();
    },
  };
}

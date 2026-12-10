/**
 * 后处理：拼接、混响、尾部折叠、归一、统计。
 *
 * 关键动作是**尾部折叠**（foldTail）：渲染时把缓冲区多渲 `tail` 个样本，
 * 然后把超出整小节长度的部分加回开头。这样混响尾巴与跨小节长音都会自然
 * 接回循环点，不需要在运行时做交叉淡化——循环点在哪里是构建期决定的。
 */

import type { StemStat } from "./types.js";

export function dbToGain(db: number): number {
  return Math.pow(10, db / 20);
}

export function gainToDb(gain: number): number {
  return gain <= 0 ? -Infinity : 20 * Math.log10(gain);
}

export function peakOf(buffer: Float32Array): number {
  let peak = 0;
  for (let i = 0; i < buffer.length; i++) {
    const value = Math.abs(buffer[i]!);
    if (value > peak) peak = value;
  }
  return peak;
}

export function rmsOf(buffer: Float32Array): number {
  if (buffer.length === 0) return 0;
  let sum = 0;
  for (let i = 0; i < buffer.length; i++) sum += buffer[i]! * buffer[i]!;
  return Math.sqrt(sum / buffer.length);
}

export function removeDc(buffer: Float32Array): void {
  if (buffer.length === 0) return;
  let mean = 0;
  for (let i = 0; i < buffer.length; i++) mean += buffer[i]!;
  mean /= buffer.length;
  if (Math.abs(mean) < 1e-9) return;
  for (let i = 0; i < buffer.length; i++) buffer[i] = buffer[i]! - mean;
}

/** 峰值归一；目标为 dBFS。返回施加的增益。 */
export function normalizePeak(buffer: Float32Array, targetDb: number): number {
  const peak = peakOf(buffer);
  if (peak <= 1e-9) return 1;
  const gain = dbToGain(targetDb) / peak;
  for (let i = 0; i < buffer.length; i++) buffer[i] = buffer[i]! * gain;
  return gain;
}

/**
 * 把 [length, length+tail) 的部分加回 [0, tail)。
 * 返回长度为 length 的视图（共享底层 buffer）。原地修改。
 */
export function foldTail(buffer: Float32Array, length: number): Float32Array {
  if (length <= 0 || length >= buffer.length) return buffer.subarray(0, Math.max(0, length));
  const tail = buffer.length - length;
  const span = Math.min(tail, length);
  for (let i = 0; i < span; i++) buffer[i] = buffer[i]! + buffer[length + i]!;
  return buffer.subarray(0, length);
}

/**
 * 简化 Schroeder 混响：6 个并联梳状 + 2 个串联全通。
 * 只输出湿声；`seconds` 决定尾巴长度（渲染缓冲区时预留），`decay` 决定反馈量。
 *
 * `variant` 用于立体声：左右声道用不同的梳状延迟（相差 0.7ms 级），
 * 两条尾巴就统计独立了。这是"同一条混响被摆到宽声场里"的正确做法，
 * 而不是把单声道湿声复制两遍（那样只是把单声道放大 6dB）。
 */
export function reverbWet(
  dry: Float32Array,
  sampleRate: number,
  decay: number,
  variant = 0,
): Float32Array {
  const wet = new Float32Array(dry.length);
  // 反馈压低一点（0.92 → 0.85）：高反馈 + 4 个梳状 = 明显的金属共鸣，
  // 那是"廉价合成器"最典型的破绽。
  const feedback = Math.max(0.4, Math.min(0.85, 0.55 + Math.min(1, decay / 5) * 0.3));
  const dampCoef = 0.3;
  // 6 个梳状、更密、更短：扩散好一些，避免单根延时线被听成"弹簧"
  const combs = [0.0231, 0.0277, 0.0313, 0.0349, 0.0397, 0.0437];
  const combGain = 1 / combs.length;
  const skew = variant === 0 ? 0 : 0.00073 * variant;

  for (const base of combs) {
    const seconds = base + skew;
    const delay = Math.max(1, Math.round(seconds * sampleRate));
    const line = new Float32Array(delay);
    let index = 0;
    let damp = 0;
    for (let i = 0; i < dry.length; i++) {
      const out = line[index]!;
      damp += (out - damp) * dampCoef;
      line[index] = dry[i]! + damp * feedback;
      index = (index + 1) % delay;
      wet[i] = wet[i]! + out * combGain;
    }
  }

  // 湿声整体做一级 2.5kHz 低通：混响的刺/金属味全在 4k 以上，干声不动。
  const lpCoef = 1 - Math.exp((-Math.PI * 2 * 2500) / sampleRate);
  let lp = 0;
  for (let i = 0; i < wet.length; i++) {
    lp += (wet[i]! - lp) * lpCoef;
    wet[i] = lp;
  }

  const g = 0.7;
  for (const base of [0.005, 0.0017]) {
    const delay = Math.max(1, Math.round((base + skew * 0.5) * sampleRate));
    const line = new Float32Array(delay);
    let index = 0;
    for (let i = 0; i < wet.length; i++) {
      const delayed = line[index]!;
      const input = wet[i]!;
      line[index] = input + delayed * g;
      wet[i] = delayed - input * g;
      index = (index + 1) % delay;
    }
  }
  return wet;
}

/** 零交叉率折算的粗略"亮度"（Hz）：只用于门禁发现"低频糊成一团"。 */
export function zeroCrossRate(buffer: Float32Array, sampleRate: number): number {
  if (buffer.length < 2) return 0;
  let crossings = 0;
  let previous = buffer[0]!;
  for (let i = 1; i < buffer.length; i++) {
    const value = buffer[i]!;
    if ((previous < 0 && value >= 0) || (previous >= 0 && value < 0)) crossings++;
    previous = value;
  }
  return (crossings * sampleRate) / (2 * buffer.length);
}

export function measureStem(id: string, buffer: Float32Array, sampleRate: number): StemStat {
  let dc = 0;
  for (let i = 0; i < buffer.length; i++) dc += buffer[i]!;
  dc = buffer.length > 0 ? Math.abs(dc / buffer.length) : 0;
  const edgeJump =
    buffer.length > 1 ? Math.abs(buffer[0]! - buffer[buffer.length - 1]!) : 0;
  return {
    id,
    samples: buffer.length,
    peakDb: gainToDb(peakOf(buffer)),
    rmsDb: gainToDb(rmsOf(buffer)),
    activeRmsDb: gainToDb(activeRms(buffer, sampleRate)),
    edgeJump,
    dcOffset: dc,
    centroidHz: zeroCrossRate(buffer, sampleRate),
  };
}

/**
 * 只在有声窗口上取 RMS：把曲子切成 50ms 窗，丢掉低于 -45dBFS 的窗再平均。
 * 这样"只在前半段出现的层"和"一直在铺的层"才具备可比性——否则稀疏层
 * 永远会被静音段拖成 -40dB，平衡门禁就变成噪音。
 */
export function activeRms(buffer: Float32Array, sampleRate: number): number {
  const window = Math.max(1, Math.round(0.05 * sampleRate));
  const floor = dbToGain(-45);
  let sum = 0;
  let counted = 0;
  for (let start = 0; start < buffer.length; start += window) {
    const end = Math.min(buffer.length, start + window);
    let energy = 0;
    for (let i = start; i < end; i++) energy += buffer[i]! * buffer[i]!;
    const rms = Math.sqrt(energy / (end - start));
    if (rms < floor) continue;
    sum += rms * rms;
    counted++;
  }
  return counted === 0 ? 0 : Math.sqrt(sum / counted);
}

/** 16bit 单声道 WAV（保留给单层核对/旧产物）。 */
export function encodeWavMono(samples: Float32Array, sampleRate: number): Uint8Array {
  const bytes = new Uint8Array(44 + samples.length * 2);
  const view = new DataView(bytes.buffer);
  const ascii = (offset: number, text: string): void => {
    for (let i = 0; i < text.length; i++) view.setUint8(offset + i, text.charCodeAt(i));
  };
  ascii(0, "RIFF");
  view.setUint32(4, 36 + samples.length * 2, true);
  ascii(8, "WAVE");
  ascii(12, "fmt ");
  view.setUint32(16, 16, true);
  view.setUint16(20, 1, true); // PCM
  view.setUint16(22, 1, true); // mono
  view.setUint32(24, sampleRate, true);
  view.setUint32(28, sampleRate * 2, true);
  view.setUint16(32, 2, true);
  view.setUint16(34, 16, true);
  ascii(36, "data");
  view.setUint32(40, samples.length * 2, true);
  for (let i = 0; i < samples.length; i++) {
    const clamped = Math.max(-1, Math.min(1, samples[i]!));
    view.setInt16(44 + i * 2, Math.round(clamped * 32767), true);
  }
  return bytes;
}

/** 16bit 立体声 WAV；`samples` 为 L,R 交错。 */
export function encodeWavStereo(samples: Float32Array, sampleRate: number): Uint8Array {
  const bytes = new Uint8Array(44 + samples.length * 2);
  const view = new DataView(bytes.buffer);
  const ascii = (offset: number, text: string): void => {
    for (let i = 0; i < text.length; i++) view.setUint8(offset + i, text.charCodeAt(i));
  };
  ascii(0, "RIFF");
  view.setUint32(4, 36 + samples.length * 2, true);
  ascii(8, "WAVE");
  ascii(12, "fmt ");
  view.setUint32(16, 16, true);
  view.setUint16(20, 1, true); // PCM
  view.setUint16(22, 2, true); // stereo
  view.setUint32(24, sampleRate, true);
  view.setUint32(28, sampleRate * 4, true); // 2ch × 16bit
  view.setUint16(32, 4, true);
  view.setUint16(34, 16, true);
  ascii(36, "data");
  view.setUint32(40, samples.length * 2, true);
  for (let i = 0; i < samples.length; i++) {
    const clamped = Math.max(-1, Math.min(1, samples[i]!));
    view.setInt16(44 + i * 2, Math.round(clamped * 32767), true);
  }
  return bytes;
}

/** 立体声尾部折叠：按帧折，不按样本折（否则左右会错位）。 */
export function foldTailStereo(
  buffer: Float32Array,
  frames: number,
  channels = 2,
): Float32Array {
  const total = Math.floor(buffer.length / channels);
  const out = buffer.subarray(0, Math.max(0, frames * channels));
  if (frames <= 0 || total <= frames) return out;
  const span = Math.min(total - frames, frames);
  for (let frame = 0; frame < span; frame++) {
    for (let channel = 0; channel < channels; channel++) {
      const head = frame * channels + channel;
      const tail = (frames + frame) * channels + channel;
      buffer[head] = buffer[head]! + buffer[tail]!;
    }
  }
  return out;
}

/** 逐声道去直流；交错布局下左右各算各的均值。 */
export function removeDcStereo(buffer: Float32Array, channels = 2): void {
  if (buffer.length === 0) return;
  const frames = Math.floor(buffer.length / channels);
  if (frames === 0) return;
  for (let channel = 0; channel < channels; channel++) {
    let mean = 0;
    for (let frame = 0; frame < frames; frame++) mean += buffer[frame * channels + channel]!;
    mean /= frames;
    if (Math.abs(mean) < 1e-9) continue;
    for (let frame = 0; frame < frames; frame++) {
      const index = frame * channels + channel;
      buffer[index] = buffer[index]! - mean;
    }
  }
}

/** 单声道下混（(L+R)/2）；统计与门禁都在下混上算，保证与旧口径可比。 */
export function downmix(buffer: Float32Array, channels = 2): Float32Array {
  if (channels === 1) return buffer;
  const frames = Math.floor(buffer.length / channels);
  const mid = new Float32Array(frames);
  for (let frame = 0; frame < frames; frame++) {
    let sum = 0;
    for (let channel = 0; channel < channels; channel++) sum += buffer[frame * channels + channel]!;
    mid[frame] = sum / channels;
  }
  return mid;
}

/**
 * 立体声宽度：0 = 完全单声道（左右逐样本相同），1 = 完全不相关。
 * 用归一化互相关系数算，比"看左右峰值差"可靠——搬两遍的单声道副本
 * 峰值也可能不同（除非真的相位一致）。
 */
export function stereoWidth(buffer: Float32Array, channels = 2): number {
  if (channels < 2) return 0;
  const frames = Math.floor(buffer.length / channels);
  let sumLR = 0;
  let sumL = 0;
  let sumR = 0;
  for (let frame = 0; frame < frames; frame++) {
    const l = buffer[frame * channels]!;
    const r = buffer[frame * channels + 1]!;
    sumLR += l * r;
    sumL += l * l;
    sumR += r * r;
  }
  if (sumL <= 1e-12 || sumR <= 1e-12) return 0;
  const correlation = sumLR / Math.sqrt(sumL * sumR);
  return Math.max(0, Math.min(1, 1 - correlation));
}

/**
 * 立体声加宽：在 M/S 域只放大**中高频的 side**，低频 side 保持原样。
 * 为什么不整体放大 side：贝斯、底鼓的 side 一旦被放大就会"相位虚"，在单声道
 * 设备（手机外放）上直接掉电平。把 side 在 140Hz 处高通后再加，宽的是声场，
 * 不是低频。
 */
export function widenStereo(
  buffer: Float32Array,
  sampleRate: number,
  sideGainDb: number,
  sideHighpass = 140,
  channels = 2,
): void {
  if (channels < 2 || sideGainDb === 0) return;
  const gain = dbToGain(sideGainDb);
  const coef = 1 - Math.exp((-Math.PI * 2 * sideHighpass) / sampleRate);
  const frames = Math.floor(buffer.length / channels);
  let low = 0;
  for (let frame = 0; frame < frames; frame++) {
    const index = frame * channels;
    const left = buffer[index]!;
    const right = buffer[index + 1]!;
    const mid = (left + right) / 2;
    const side = (left - right) / 2;
    low += (side - low) * coef;
    const high = side - low;
    const widened = side + high * (gain - 1);
    buffer[index] = mid + widened;
    buffer[index + 1] = mid - widened;
  }
}

/**
 * 高频架式衰减（master tone）：`low + high * g`，一阶分频。
 * 用途只有一个——把"刺"的那一段（3–5kHz）整体压一点，而不动中低频。
 */
export function shelfCut(
  buffer: Float32Array,
  sampleRate: number,
  shelfDb: number,
  shelfHz: number,
  channels = 2,
): void {
  if (shelfDb === 0) return;
  const gain = dbToGain(shelfDb);
  const coef = 1 - Math.exp((-Math.PI * 2 * shelfHz) / sampleRate);
  const frames = Math.floor(buffer.length / channels);
  for (let channel = 0; channel < channels; channel++) {
    let low = 0;
    for (let frame = 0; frame < frames; frame++) {
      const index = frame * channels + channel;
      const value = buffer[index]!;
      low += (value - low) * coef;
      buffer[index] = low + (value - low) * gain;
    }
  }
}

/** 立体声层的统计：峰值/边缘取两声道更差的一侧，其余在下混上算。 */
export function measureStereo(
  id: string,
  buffer: Float32Array,
  sampleRate: number,
  channels = 2,
): StemStat {
  const frames = Math.floor(buffer.length / channels);
  const mid = downmix(buffer, channels);
  let peak = 0;
  let edgeJump = 0;
  let dcOffset = 0;
  for (let channel = 0; channel < channels; channel++) {
    let mean = 0;
    for (let frame = 0; frame < frames; frame++) {
      const value = buffer[frame * channels + channel]!;
      mean += value;
      const abs = Math.abs(value);
      if (abs > peak) peak = abs;
    }
    mean = frames > 0 ? Math.abs(mean / frames) : 0;
    if (mean > dcOffset) dcOffset = mean;
    if (frames > 1) {
      const jump = Math.abs(
        buffer[channel]! - buffer[(frames - 1) * channels + channel]!,
      );
      if (jump > edgeJump) edgeJump = jump;
    }
  }
  return {
    id,
    samples: buffer.length,
    peakDb: gainToDb(peak),
    rmsDb: gainToDb(rmsOf(buffer)),
    activeRmsDb: gainToDb(activeRms(mid, sampleRate)),
    edgeJump,
    dcOffset,
    centroidHz: zeroCrossRate(mid, sampleRate),
  };
}

/**
 * 交错立体声 → 左右两条独立数组。
 *
 * 运行期把渲染结果塞进 `AudioBuffer` 需要逐声道写入（`copyToChannel`），
 * 而烘焙管线里一直是交错格式；这是两条管线之间唯一需要转换的一步。
 */
export function deinterleaveStereo(buffer: Float32Array, channels = 2): { left: Float32Array; right: Float32Array } {
  const frames = Math.floor(buffer.length / channels);
  const left = new Float32Array(frames);
  const right = new Float32Array(frames);
  for (let frame = 0; frame < frames; frame++) {
    left[frame] = buffer[frame * channels]!;
    right[frame] = channels > 1 ? buffer[frame * channels + 1]! : buffer[frame * channels]!;
  }
  return { left, right };
}

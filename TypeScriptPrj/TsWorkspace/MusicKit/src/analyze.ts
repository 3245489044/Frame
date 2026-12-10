/**
 * 音乐分析：把一段 PCM 变成"能看出来哪里不对"的证据。
 *
 * 这里只做确定性测量，不做判断——判断（区间、权重、排名）放在调用方，
 * 因为"好听"取决于场景与偏好，不该固化进框架。
 *
 * 输出刻意做成小而可画的形状（10fps、32 个对数频带、uint8 量化），
 * 一张页面上百首也不至于卡住：分析一次、缓存下来，不重复烘焙。
 */

export interface DecodedWav {
  sampleRate: number;
  channels: number;
  /** 交错 16bit PCM 解出的浮点样本。 */
  data: Float32Array;
}

/** 16bit PCM WAV 解码（只认本仓库烘焙出的格式，遇到别的直接抛错）。 */
export function decodeWav(bytes: Uint8Array): DecodedWav {
  const view = new DataView(bytes.buffer, bytes.byteOffset, bytes.byteLength);
  const tag = (offset: number): string =>
    String.fromCharCode(bytes[offset]!, bytes[offset + 1]!, bytes[offset + 2]!, bytes[offset + 3]!);
  if (tag(0) !== 'RIFF' || tag(8) !== 'WAVE') throw new Error('[music-kit] 不是 WAV');

  let offset = 12;
  let channels = 0;
  let sampleRate = 0;
  let bits = 0;
  let dataStart = -1;
  let dataLength = 0;
  while (offset + 8 <= bytes.length) {
    const id = tag(offset);
    const size = view.getUint32(offset + 4, true);
    const body = offset + 8;
    if (id === 'fmt ') {
      channels = view.getUint16(body + 2, true);
      sampleRate = view.getUint32(body + 4, true);
      bits = view.getUint16(body + 14, true);
    } else if (id === 'data') {
      dataStart = body;
      dataLength = Math.min(size, bytes.length - body);
    }
    offset = body + size + (size % 2);
  }
  if (dataStart < 0 || channels < 1 || sampleRate < 1) throw new Error('[music-kit] WAV 头不完整');
  if (bits !== 16) throw new Error(`[music-kit] 只支持 16bit PCM，当前 ${bits}bit`);

  const frames = Math.floor(dataLength / (channels * 2));
  const data = new Float32Array(frames * channels);
  for (let i = 0; i < frames * channels; i++) {
    data[i] = view.getInt16(dataStart + i * 2, true) / 32768;
  }
  return { sampleRate, channels, data };
}

/** 分析参数：10fps / 32 个对数频带，够看出刺耳、空段、嗡嗡，又不至于撑爆页面。 */
export interface AnalyzeOptions {
  fps?: number;
  bands?: number;
  /** 频带范围（Hz）；超出预览采样率奈奎斯特的部分自动截断。 */
  minHz?: number;
  maxHz?: number;
  fftSize?: number;
}

export interface Spectrogram {
  bands: number;
  frames: number;
  fps: number;
  minHz: number;
  maxHz: number;
  /** 行优先：frame * bands + band，0..255。 */
  data: Uint8Array;
}

export interface TrackAnalysis {
  seconds: number;
  sampleRate: number;
  channels: number;
  /** 每帧 RMS（dBFS）。 */
  envelopeDb: Float32Array;
  /** 每帧立体声宽度：1−左右相关，0 = 完全单声道。 */
  width: Float32Array;
  spectrogram: Spectrogram;
  /** 全曲统计（dB 相对总能量）。 */
  hf4kDb: number;
  hf8kDb: number;
  peakDb: number;
  rmsDb: number;
}

const DEFAULT_OPTIONS: Required<AnalyzeOptions> = {
  fps: 10,
  bands: 32,
  minHz: 60,
  maxHz: 8000,
  fftSize: 1024,
};

/** radix-2 FFT（原地，输入实部/虚部数组）。 */
function fft(re: Float32Array, im: Float32Array): void {
  const n = re.length;
  for (let i = 1, j = 0; i < n; i++) {
    let bit = n >> 1;
    for (; j & bit; bit >>= 1) j ^= bit;
    j ^= bit;
    if (i < j) {
      const tr = re[i]!;
      re[i] = re[j]!;
      re[j] = tr;
      const ti = im[i]!;
      im[i] = im[j]!;
      im[j] = ti;
    }
  }
  for (let len = 2; len <= n; len <<= 1) {
    const angle = (-2 * Math.PI) / len;
    const wr = Math.cos(angle);
    const wi = Math.sin(angle);
    for (let i = 0; i < n; i += len) {
      let cr = 1;
      let ci = 0;
      for (let k = 0; k < len / 2; k++) {
        const ur = re[i + k]!;
        const ui = im[i + k]!;
        const vr = re[i + k + len / 2]! * cr - im[i + k + len / 2]! * ci;
        const vi = re[i + k + len / 2]! * ci + im[i + k + len / 2]! * cr;
        re[i + k] = ur + vr;
        im[i + k] = ui + vi;
        re[i + k + len / 2] = ur - vr;
        im[i + k + len / 2] = ui - vi;
        const nextCr = cr * wr - ci * wi;
        ci = cr * wi + ci * wr;
        cr = nextCr;
      }
    }
  }
}

/** 下混到单声道：分析用，不改变原始数据。 */
function monoSamples(data: Float32Array, channels: number): Float32Array {
  if (channels === 1) return data;
  const frames = Math.floor(data.length / channels);
  const out = new Float32Array(frames);
  for (let frame = 0; frame < frames; frame++) {
    let sum = 0;
    for (let channel = 0; channel < channels; channel++) sum += data[frame * channels + channel]!;
    out[frame] = sum / channels;
  }
  return out;
}

export function analyzePcm(
  data: Float32Array,
  sampleRate: number,
  channels: number,
  options: AnalyzeOptions = {},
): TrackAnalysis {
  const opts = { ...DEFAULT_OPTIONS, ...options };
  const mono = monoSamples(data, channels);
  const frames = mono.length;
  const seconds = frames / sampleRate;
  const frameCount = Math.max(1, Math.round(seconds * opts.fps));
  const hopSamples = sampleRate / opts.fps;

  const envelopeDb = new Float32Array(frameCount);
  const width = new Float32Array(frameCount);
  const nyquist = sampleRate / 2;
  const maxHz = Math.min(opts.maxHz, nyquist * 0.95);
  const spec = {
    bands: opts.bands,
    frames: frameCount,
    fps: opts.fps,
    minHz: opts.minHz,
    maxHz,
    data: new Uint8Array(frameCount * opts.bands),
  };

  const binHz = sampleRate / opts.fftSize;
  const bandEdges: number[] = [];
  for (let band = 0; band <= opts.bands; band++) {
    const t = band / opts.bands;
    bandEdges.push(opts.minHz * Math.pow(maxHz / opts.minHz, t));
  }

  const re = new Float32Array(opts.fftSize);
  const im = new Float32Array(opts.fftSize);
  const window = new Float32Array(opts.fftSize);
  for (let i = 0; i < opts.fftSize; i++) {
    window[i] = 0.5 - 0.5 * Math.cos((2 * Math.PI * i) / (opts.fftSize - 1));
  }

  let hf4k = 0;
  let hf8k = 0;
  let total = 0;
  let peak = 0;

  for (let frame = 0; frame < frameCount; frame++) {
    const start = Math.max(0, Math.min(frames - 1, Math.round(frame * hopSamples)));
    const end = Math.min(frames, Math.round((frame + 1) * hopSamples));
    const count = Math.max(1, end - start);

    // 包络：该帧的 RMS
    let sumSq = 0;
    let sumL = 0;
    let sumR = 0;
    for (let i = start; i < end; i++) {
      const value = mono[i]!;
      sumSq += value * value;
      if (Math.abs(value) > peak) peak = Math.abs(value);
      if (channels > 1) {
        const l = data[i * channels]!;
        const r = data[i * channels + 1]!;
        sumL += l;
        sumR += r;
      }
    }
    envelopeDb[frame] = 20 * Math.log10(Math.max(1e-6, Math.sqrt(sumSq / count)));

    // 宽度：该帧左右样本的相关系数
    if (channels > 1) {
      let ll = 0;
      let rr = 0;
      let lr = 0;
      for (let i = start; i < end; i++) {
        const l = data[i * channels]!;
        const r = data[i * channels + 1]!;
        ll += l * l;
        rr += r * r;
        lr += l * r;
      }
      const denom = Math.sqrt(ll * rr);
      width[frame] = denom > 1e-12 ? Math.max(0, Math.min(1, 1 - lr / denom)) : 0;
    }

    // 频谱：以帧中心为中心取一窗
    const center = Math.floor((start + end) / 2);
    const half = opts.fftSize >> 1;
    for (let i = 0; i < opts.fftSize; i++) {
      const index = center - half + i;
      re[i] = index >= 0 && index < frames ? mono[index]! * window[i]! : 0;
      im[i] = 0;
    }
    fft(re, im);

    const power = new Float32Array(opts.fftSize / 2);
    for (let bin = 1; bin < opts.fftSize / 2; bin++) {
      power[bin] = re[bin]! * re[bin]! + im[bin]! * im[bin]!;
    }

    for (let band = 0; band < opts.bands; band++) {
      const lo = bandEdges[band]!;
      const hi = bandEdges[band + 1]!;
      const from = Math.max(1, Math.floor(lo / binHz));
      const to = Math.max(from + 1, Math.min(power.length - 1, Math.ceil(hi / binHz)));
      let energy = 0;
      for (let bin = from; bin < to; bin++) energy += power[bin]!;
      energy /= to - from;
      // −80..0dB → 0..255，便于直接当灰度画
      const db = 10 * Math.log10(energy + 1e-12);
      spec.data[frame * opts.bands + band] = Math.max(0, Math.min(255, Math.round((db + 80) * (255 / 80))));
    }

    for (let bin = 1; bin < power.length; bin++) {
      const hz = bin * binHz;
      total += power[bin]!;
      if (hz >= 4000) hf4k += power[bin]!;
      if (hz >= 8000) hf8k += power[bin]!;
    }
  }

  const rmsSq = envelopeDb.reduce((sum, db) => sum + Math.pow(10, db / 10), 0) / frameCount;
  return {
    seconds,
    sampleRate,
    channels,
    envelopeDb,
    width,
    spectrogram: spec,
    hf4kDb: 10 * Math.log10((hf4k + 1e-12) / (total + 1e-12)),
    hf8kDb: 10 * Math.log10((hf8k + 1e-12) / (total + 1e-12)),
    peakDb: 20 * Math.log10(Math.max(1e-6, peak)),
    rmsDb: 10 * Math.log10(rmsSq + 1e-12),
  };
}

/** 逐小节 RMS（dBFS）；用于看结构（前奏静、break 抽空、加花回来）。 */
export function barRmsDb(
  data: Float32Array,
  sampleRate: number,
  channels: number,
  bpm: number,
  bars: number,
  beatsPerBar = 4,
): Float32Array {
  const mono = monoSamples(data, channels);
  const secondsPerBar = (60 / bpm) * beatsPerBar;
  const out = new Float32Array(bars);
  for (let bar = 0; bar < bars; bar++) {
    const from = Math.floor(bar * secondsPerBar * sampleRate);
    const to = Math.min(mono.length, Math.floor((bar + 1) * secondsPerBar * sampleRate));
    let sumSq = 0;
    let count = 0;
    for (let i = from; i < to; i++) {
      sumSq += mono[i]! * mono[i]!;
      count++;
    }
    out[bar] = count > 0 ? 20 * Math.log10(Math.max(1e-6, Math.sqrt(sumSq / count))) : -120;
  }
  return out;
}

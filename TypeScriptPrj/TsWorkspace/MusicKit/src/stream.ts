/**
 * 流式合成器：按"块"生成 PCM，而不是先把整首算成一整段。
 *
 * 为什么要它：把 17 秒立体声算完，内存里就是 4.4MB；100 首同时算就是 440MB。
 * 试听页只要"此刻这 1024 帧"，多一个样本都不该留着。于是：
 *
 * - 音符表（`expandStem` 的结果）是唯一的"数据"，一首约 10–25KB；
 * - 每个正在发声的音符只保留**振荡器状态**：几个相位、一个包络计数、
 *   弦乐一条延迟线（低音 40Hz 在 32k 下 800 个样本 ≈ 3KB）；
 * - 混响是 Schroeder 网络，延迟线约 30KB，跟着时间连续走；
 * - 每块输出到调用方给的 buffer，算完就丢。
 *
 * 常驻内存因此是**百 KB 级**，与曲目数量、时长无关。
 *
 * 与烘焙版的差异（有意为之，都可解释）：
 * 1. 不再做"整段算完再回头找峰值"的逐音归一，改成按分音增益和估一个固定系数；
 *    剩下的整体电平差由构建期量出的单个 `gain` 标量补齐，误差在 ±1dB 内；
 * 2. 不做尾部折叠：连续流本身就在循环，尾巴自然接进下一遍，不需要折叠；
 * 3. 分音按音符实际频率直接算，不再把 one-shot 变速播放（等价，且没有变速失真）。
 */

import { instrumentRecipe, type InstrumentRecipe } from "./instruments.js";
import { dbToGain } from "./post.js";
import { createRng } from './rng.js';
import { midiToHz } from "./scale.js";
import { barSeconds, expandStem } from "./sequence.js";
import type { MusicLibrary, MusicTrack, MusicVoice, ScheduledNote } from "./types.js";

const TAU = Math.PI * 2;
const PERCUSSION = new Set(["kick", "snare", "tom", "rim", "hat", "shaker", "ride"]);

/**
 * 正弦查表（8192 点 + 线性插值）。
 *
 * 一段 30 秒的曲子、十来件乐器同响，逐样本 `Math.sin` 要跑两亿次以上——这是构建
 * 一次要半小时的真正原因，也是浏览器里 ScriptProcessor 卡顿的原因。查表的误差
 * 到 -80dB 以下，听不出来；速度上快 5–8 倍。
 */
const SIN_BITS = 13;
const SIN_SIZE = 1 << SIN_BITS;
const SIN_MASK = SIN_SIZE - 1;
const SIN_TABLE = new Float32Array(SIN_SIZE + 1);
for (let i = 0; i <= SIN_SIZE; i++) SIN_TABLE[i] = Math.sin((TAU * i) / SIN_SIZE);

/** `phase` 单位是"圈"（0–1），与相位数组的存放方式一致。 */
function fastSin(phase: number): number {
  const x = phase * SIN_SIZE;
  const index = x | 0;
  const frac = x - index;
  const a = SIN_TABLE[index & SIN_MASK]!;
  return a + (SIN_TABLE[(index + 1) & SIN_MASK]! - a) * frac;
}

/** 一条正在发声的音符：只有振荡器/滤波器状态，没有音频缓冲。 */
interface VoiceState {
  readonly note: ScheduledNote;
  readonly voice: MusicVoice;
  readonly recipe: InstrumentRecipe | null;
  readonly instrument: string;
  /** 音符进入时的绝对帧号。 */
  readonly startFrame: number;
  readonly bodyFrames: number;
  readonly releaseFrames: number;
  amp: number;
  readonly sustain: number;
  readonly attackFrames: number;
  readonly decayFrames: number;
  readonly durSeconds: number;
  readonly vibratoCents: number;
  readonly tonal: boolean;
  /** 每层（栈）的失谐、左右增益；相位数组按分音展开。 */
  readonly layers: Array<{
    detune: number;
    /** 失谐折算成频率比，起音时算一次（原来逐样本 `2^(c/1200)`）。 */
    ratio: number;
    gainL: number;
    gainR: number;
    phases: Float64Array;
    /** 分音的指数衰减用乘法递推：`env *= mul`，逐样本不再算 exp。 */
    partialEnv: Float64Array;
    partialMul: Float64Array;
    fmCarrier: number;
    fmMod: number;
    /** FM 调制指数的指数衰减也走乘法递推。 */
    fmIndexEnv: number;
    fmIndexMul: number;
    ks: Float32Array | null;
    ksIndex: number;
    ksPrev: number;
  }>;
  readonly cut: number;
  lp1: number;
  lp2: number;
  lpCoef: number;
  /** 音色低通的系数与阶数：起音时算一次，逐样本不做 exp。 */
  recipeCoef: number;
  lowpass2: boolean;
  /** fm/string 的整体衰减，同样是乘法递推。 */
  decayEnv: number;
  decayMul: number;
  noiseEnv: number;
  noiseMul: number;
  breathEnv: number;
  breathMul: number;
  noiseState: { x1: number; x2: number; y1: number; y2: number; b0: number; b2: number; a1: number; a2: number } | null;
  /** 这个音符的确定性噪声种子（xorshift 状态），逐样本推进，不再每帧算一遍 hash。 */
  noiseSeed: number;
  /** 本样本的左右输出：用字段传结果，避免每样本分配一个数组。 */
  outL: number;
  outR: number;
  breathPhase: number;
  breathLow: number;
}

export interface StreamOptions {
  sampleRate?: number;
  blockFrames?: number;
  /**
   * 构建期量出来的流式增益：把本引擎自己的整圈峰值抬到与烘焙版同一目标。
   * 不做 per-note 归一（那要整段回溯），因此唯一需要补偿的就是这一个标量。
   */
  gain?: number;
}

/**
 * 一条曲目的流式播放器。调用 `renderBlock(left, right)` 取下一块，
 * 时间轴连续、无穷循环；`seek(seconds)` 重置到循环内的某个点。
 */
export class TrackStream {
  readonly sampleRate: number;
  readonly blockFrames: number;
  readonly loopSeconds: number;
  private readonly track: MusicTrack;
  private readonly library: MusicLibrary;
  private readonly gain: number;
  private readonly notes: ScheduledNote[];
  private readonly tonal: boolean;
  private readonly kickFrames: number[];
  private readonly duck: { depth: number; floor: number; attack: number; release: number } | null;
  private readonly reverb: ReverbState | null;
  private readonly reverbWet: number;
  private readonly width: { sideGainDb: number; sideHighpass: number } | null;
  private readonly tone: { shelfDb: number; shelfHz: number } | null;
  /** 已触发的音符数（诊断用：应与音符表条数对上）。 */
  spawned = 0;
  private cursorFrame = 0;
  private nextNote = 0;
  private active: VoiceState[] = [];
  // 后处理状态：全部是单极点滤波器的历史值
  private sideLow = 0;
  private toneLowL = 0;
  private toneLowR = 0;
  private dcL = 0;
  private dcR = 0;
  private dcPrevL = 0;
  private dcPrevR = 0;
  private duckGain = 1;
  /** 侧链的底鼓游标（按循环内帧号单调前进）。 */
  private duckNext = 0;
  private lastLoopPos = -1;
  /** 上一条循环里"最近的底鼓"在圈内的位置；回绕之后它是唯一能对上的时间锚点。 */
  private lastKick = -1;
  /** 已经至少跨过一次循环回绕：此时 `duckNext === 0` 意味着最近的底鼓在上一圈。 */
  private wrapped = false;
  /** 侧链包络的递推量：`duckQ` 0=不压、1=压到底，attack 段线性爬升、之后指数回落。 */
  private duckQ = 0;
  private readonly duckMul: number;
  private reverbL = 0;
  private reverbR = 0;
  /** `音色|音高|力度层 → 峰值`：每个键只算一次，几十个标量。 */
  private readonly peakCache = new Map<string, number>();

  constructor(track: MusicTrack, library: MusicLibrary, options: StreamOptions = {}) {
    this.track = track;
    this.library = library;
    this.sampleRate = Math.max(8000, Math.round(options.sampleRate ?? 32000));
    this.blockFrames = Math.max(64, Math.round(options.blockFrames ?? 1024));
    this.loopSeconds = track.bars * barSeconds(track);
    this.gain = options.gain ?? 1;

    const notes: ScheduledNote[] = [];
    let tonal = false;
    for (const stem of track.stems) {
      const gain = stem.gain ?? 1;
      for (const note of expandStem(track, stem, library)) {
        // 层增益折进每个音符，省掉一整套"层总线"。
        notes.push({ ...note, velocity: note.velocity * gain });
        const instrument = library.voices[note.voiceId]?.instrument ?? "";
        if (!PERCUSSION.has(instrument)) tonal = true;
      }
    }
    notes.sort((a, b) => a.start - b.start);
    this.notes = notes;
    this.tonal = tonal;
    this.kickFrames = notes
      .filter((note) => (library.voices[note.voiceId]?.instrument ?? "") === "kick")
      .map((note) => Math.round(note.start * this.sampleRate));
    this.lastKick = this.kickFrames.length > 0 ? this.kickFrames[this.kickFrames.length - 1]! : -1;

    const duck = track.sidechain === null ? null : (track.sidechain ?? { depthDb: 3.5 });
    this.duck = duck && duck.depthDb > 0 && this.kickFrames.length > 0
      ? { depth: Math.abs(duck.depthDb), floor: dbToGain(-Math.abs(duck.depthDb)), attack: Math.round(0.005 * this.sampleRate), release: Math.round(0.15 * this.sampleRate) }
      : null;

    const reverb = track.reverb ?? null;
    this.reverb = reverb && reverb.wet > 0 ? new ReverbState(reverb.decay, this.sampleRate) : null;
    this.reverbWet = reverb?.wet ?? 0;
    this.width = track.width === null ? null : (track.width ?? { sideGainDb: 3, sideHighpass: 140 });
    this.tone = track.tone ?? null;
    this.duckMul = Math.exp(-1 / Math.max(1, 0.15 * this.sampleRate));
    this.reset();
  }

  /** 常驻内存估算（字节）：音符表 + 振荡器状态 + 混响延迟线。 */
  memoryBytes(): number {
    let bytes = this.notes.length * 96;
    bytes += this.active.reduce((sum, voice) => {
      let size = 256;
      for (const layer of voice.layers) {
        size += layer.phases.byteLength + (layer.ks?.byteLength ?? 0);
      }
      return sum + size;
    }, 0);
    bytes += this.reverb?.bytes ?? 0;
    return bytes;
  }

  /** 回到循环起点；混响延迟线一并清空（seek 允许一点点尾音突变）。 */
  seek(seconds: number): void {
    const normalized = ((seconds % this.loopSeconds) + this.loopSeconds) % this.loopSeconds;
    this.cursorFrame = Math.round(normalized * this.sampleRate);
    this.reset();
    this.nextNote = this.notes.findIndex((note) => note.start * this.sampleRate >= this.cursorFrame);
    if (this.nextNote < 0) this.nextNote = this.notes.length;
  }

  private reset(): void {
    this.active = [];
    this.sideLow = 0;
    this.toneLowL = 0;
    this.toneLowR = 0;
    this.dcL = 0;
    this.dcR = 0;
    this.dcPrevL = 0;
    this.dcPrevR = 0;
    this.duckGain = 1;
    this.duckNext = 0;
    this.duckQ = 0;
    this.wrapped = false;
    // 游标复位而不清 `lastLoopPos`，会让 seek 后的第一帧被误判成"回绕"，
    // 于是把开头到目标点之间的所有音符一次性重触发（拖进度条就是一声炸响）。
    this.lastLoopPos = -1;
    this.reverb?.reset();
  }

  /** 填一块：`left`/`right` 长度必须 ≥ blockFrames。 */
  renderBlock(left: Float32Array, right: Float32Array): void {
    const frames = Math.min(this.blockFrames, left.length, right.length);
    const sr = this.sampleRate;
    const loopFrames = Math.round(this.loopSeconds * sr);
    const duck = this.duck;
    const kickFrames = this.kickFrames;

    for (let i = 0; i < frames; i++) {
      const frame = this.cursorFrame + i;
      const loopPos = frame % loopFrames;
      const time = loopPos / sr;

      // 新音符进入：游标只前进，循环回到开头时归零。
      // 这里必须是"比较一次"而不是每次跨循环再搜一遍：后者会让每个样本重复触发整圈音符。
      if (loopPos < this.lastLoopPos) {
        this.nextNote = 0;
        // 侧链游标也要归零，否则新一圈的底鼓永远不会再被 >0 的游标看见。
        this.duckNext = 0;
        this.wrapped = true;
        this.lastLoopPos = 0;
      }
      this.lastLoopPos = loopPos;
      while (this.nextNote < this.notes.length) {
        const note = this.notes[this.nextNote]!;
        if (Math.round(note.start * sr) > loopPos) break;
        this.spawn(note, frame);
        this.nextNote++;
      }

      // 侧链：底鼓之后 5ms 压到底、150ms 指数恢复。指数用乘法递推，逐帧一次 exp 都不做。
      //
      // "距最近底鼓多久"必须按循环取模。回绕之后最近的底鼓落在上一圈，
      // 直接用 loopPos 减它的圈内位置会得到负数：duckQ 变负、duckGain 被放大到上万倍，
      // 于是每过一次循环点，整段音乐就变成削平的噪音（实测 +56.8dB、47.8% 样本超出 ±1）。
      if (duck) {
        while (this.duckNext < kickFrames.length && kickFrames[this.duckNext]! <= loopPos) {
          this.duckNext++;
          this.duckQ = 0;
        }
        let since = -1;
        if (this.duckNext > 0) {
          since = loopPos - kickFrames[this.duckNext - 1]!;
        } else if (this.wrapped && this.lastKick >= 0 && this.lastKick < loopFrames) {
          since = loopPos + loopFrames - this.lastKick;
        }
        if (since >= 0) {
          this.duckQ = since < duck.attack ? since / duck.attack : this.duckQ * this.duckMul;
          // 兜底：包络只允许落在 [0,1]，任何未来的算术错误最多是"该压没压"，不会变成增益失控。
          this.duckQ = this.duckQ < 0 ? 0 : this.duckQ > 1 ? 1 : this.duckQ;
          this.duckGain = 1 - (1 - duck.floor) * this.duckQ;
        } else {
          this.duckQ = 0;
          this.duckGain = 1;
        }
      }

      let sampleL = 0;
      let sampleR = 0;
      for (let v = 0; v < this.active.length; v++) {
        const voice = this.active[v]!;
        const local = frame - voice.startFrame;
        if (local < 0) continue;
        if (local >= voice.bodyFrames + voice.releaseFrames) continue;
        this.tick(voice, local);
        const duckable = voice.tonal && this.duck ? this.duckGain : 1;
        sampleL += voice.outL * duckable;
        sampleR += voice.outR * duckable;
      }

      // 混响接在混音上：每层用的是同一条网络，线性系统里"先混后响"与"先响后混"等价。
      if (this.reverb) {
        this.reverb.step(sampleL, sampleR);
        sampleL += this.reverbL * this.reverbWet;
        sampleR += this.reverbR * this.reverbWet;
      }

      // 去直流：一阶高通，等价于 removeDcStereo 的近似（流式必须用滤波器）。
      const dcCoef = 0.0005;
      const outL = sampleL - this.dcPrevL + (1 - dcCoef) * this.dcL;
      const outR = sampleR - this.dcPrevR + (1 - dcCoef) * this.dcR;
      this.dcPrevL = sampleL;
      this.dcPrevR = sampleR;
      this.dcL = outL;
      this.dcR = outR;

      left[i] = outL * this.gain;
      right[i] = outR * this.gain;
    }

    // 立体声加宽与主音色：都作用在混音上，参数是 track 级的，与烘焙一致。
    if (this.width && this.width.sideGainDb !== 0) this.widen(left, right, frames);
    if (this.tone) this.shelf(left, right, frames);

    this.cursorFrame += frames;
    // 清掉已经结束的音符，避免 active 无限增长。
    this.active = this.active.filter((voice) => this.cursorFrame - voice.startFrame < voice.bodyFrames + voice.releaseFrames);
  }


  private widen(left: Float32Array, right: Float32Array, frames: number): void {
    const width = this.width!;
    const gain = dbToGain(width.sideGainDb);
    const coef = 1 - Math.exp((-TAU * width.sideHighpass) / this.sampleRate);
    for (let i = 0; i < frames; i++) {
      const l = left[i]!;
      const r = right[i]!;
      const mid = (l + r) / 2;
      const side = (l - r) / 2;
      this.sideLow += (side - this.sideLow) * coef;
      const high = side - this.sideLow;
      const widened = side + high * (gain - 1);
      left[i] = mid + widened;
      right[i] = mid - widened;
    }
  }

  private shelf(left: Float32Array, right: Float32Array, frames: number): void {
    const tone = this.tone!;
    const gain = dbToGain(tone.shelfDb);
    const coef = 1 - Math.exp((-TAU * tone.shelfHz) / this.sampleRate);
    for (let i = 0; i < frames; i++) {
      this.toneLowL += (left[i]! - this.toneLowL) * coef;
      this.toneLowR += (right[i]! - this.toneLowR) * coef;
      left[i] = this.toneLowL + (left[i]! - this.toneLowL) * gain;
      right[i] = this.toneLowR + (right[i]! - this.toneLowR) * gain;
    }
  }

  private spawn(note: ScheduledNote, startFrame: number): void {
    const voice = this.buildVoice(note, startFrame, null);
    if (!voice) return;
    // 逐音归一：烘焙版是"整段算完再回头找峰值"，流式不能留缓冲区，于是用同一套内核
    // "空跑"出这一个音的峰值，再把这个标量乘进 amp。
    //
    // 峰值只由（音色、音高、力度层）决定，与音符长度无关——所以按这三个键缓存：
    // 一首曲子里同一个贝斯音高会重复几十次，只有第一次真的算。
    const layer = note.velocity >= 0.7 ? "h" : "s";
    const key = `${voice.instrument}|${note.midi}|${layer}`;
    let peak = this.peakCache.get(key);
    if (peak === undefined) {
      const probe = this.buildVoice(note, startFrame, 1);
      peak = 0;
      if (probe) {
        // 只跑到 1.5s：one-shot 的峰值一定在起振附近，跑完整个音是浪费。
        const total = Math.min(probe.bodyFrames + probe.releaseFrames, Math.round(1.5 * this.sampleRate));
        for (let local = 0; local < total; local += 16) {
          this.tick(probe, local);
          const value = Math.max(Math.abs(probe.outL), Math.abs(probe.outR));
          if (value > peak) peak = value;
        }
      }
      this.peakCache.set(key, peak);
    }
    // 与烘焙版一致：先把 one-shot 峰值归到 0.9（探针量出来的就是它），再乘力度与音色增益。
    if (peak > 1e-6) voice.amp = (voice.amp * 0.9) / peak;
    this.spawned++;
    this.active.push(voice);
  }

  /** 造一个音符的状态；`ampOverride` 给"空跑取峰值"的探针用。 */
  private buildVoice(note: ScheduledNote, startFrame: number, ampOverride: number | null): VoiceState | null {
    const voice = this.library.voices[note.voiceId];
    if (!voice) return null;
    const instrument = voice.instrument ?? "";
    const recipe = instrument ? (instrumentRecipe(instrument) ?? null) : null;
    const velocity = Math.max(0, Math.min(1, note.velocity));
    const env = voice.envelope;
    const stack = voice.stack && voice.stack.length > 0 ? voice.stack : [{ detuneCents: 0, pan: 0, gain: 1 }];
    const partials = recipe?.partials ?? [];
    // 同一层的不同音符若从同一相位起振，重叠时会同相叠加：峰值被顶高、RMS 反而低。
    // 采样器靠"不同音高 ↔ 不同播放速率 + humanize 失谐"天然散开，这里补上同样的两件事：
    // 一个每音符确定性的微小失谐，和一个确定性随机初相。
    const rng = createRng(`stream:${note.seed}`);
    const spread = voice.humanizeCents ? rng.signed() * voice.humanizeCents : 0;
    const phase0 = rng.next();
    const freq = midiToHz(note.midi);

    const layers = stack.map((layer) => {
      const pan = Math.max(-1, Math.min(1, layer.pan));
      const theta = ((pan + 1) * Math.PI) / 4;
      const gain = layer.gain ?? 1;
      const period = recipe?.kernel === "string" ? Math.max(2, Math.round(this.sampleRate / freq)) : 0;
      const soft = instrument ? velocity < 0.7 : false;
      const upper = soft ? 0.72 : 1;
      const partialEnv = new Float64Array(Math.max(1, partials.length));
      const partialMul = new Float64Array(Math.max(1, partials.length));
      for (let p = 0; p < partials.length; p++) {
        const partial = partials[p]!;
        partialEnv[p] = partial.gain * (partial.ratio > 1 ? upper : 1);
        partialMul[p] = Math.exp(-1 / Math.max(1, Math.max(0.02, partial.decay) * this.sampleRate));
      }
      const detune = (layer.detuneCents ?? 0) + (voice.detune ?? 0) + spread;
      return {
        detune,
        ratio: Math.pow(2, detune / 1200),
        gainL: Math.cos(theta) * gain,
        gainR: Math.sin(theta) * gain,
        phases: initPhases(partials.length, recipe?.driftHz ?? 0, phase0),
        partialEnv,
        partialMul,
        fmCarrier: 0,
        fmMod: 0,
        fmIndexEnv: 1,
        fmIndexMul: recipe?.fm
          ? Math.exp(-1 / Math.max(1, Math.max(0.02, recipe.fm.indexDecay) * this.sampleRate))
          : 1,
        ks: period > 0 ? this.excite(period, recipe!) : null,
        ksIndex: 0,
        ksPrev: 0,
      };
    });

    return {
      note,
      voice,
      recipe,
      instrument,
      startFrame,
      bodyFrames: Math.max(1, Math.round(note.duration * this.sampleRate)),
      releaseFrames: Math.max(1, Math.round(env.release * this.sampleRate)),
      amp: ampOverride ?? (voice.gain ?? 1) * velocity,
      sustain: Math.max(0, Math.min(1, env.sustain)),
      attackFrames: Math.max(1, Math.round(env.attack * this.sampleRate)),
      decayFrames: Math.max(1, Math.round(env.decay * this.sampleRate)),
      durSeconds: note.duration,
      vibratoCents: this.vibratoOf(voice, note.duration),
      tonal: !PERCUSSION.has(instrument),
      layers,
      cut: 0,
      lp1: 0,
      lp2: 0,
      lpCoef: 1 - Math.exp((-TAU * Math.min(1200 + 9000 * Math.pow(velocity, 1.4), this.sampleRate * 0.45)) / this.sampleRate),
      recipeCoef: 1 - Math.exp((-TAU * Math.min(recipe?.lowpass ?? 4000, this.sampleRate * 0.45)) / this.sampleRate),
      lowpass2: (recipe?.slope ?? 1) >= 2,
      noiseState: recipe?.noise ? this.biquad(recipe.noise.bandHz, recipe.noise.bandQ ?? 1) : null,
      noiseSeed: seedOf(`${note.seed}:noise`),
      decayEnv: 1,
      decayMul: recipe
        ? Math.exp(
            -1 /
              Math.max(
                1,
                (recipe.kernel === "string" ? Math.max(0.1, recipe.decay ?? 1.6) * 3 : Math.max(0.05, recipe.decay ?? 1.6)) *
                  this.sampleRate,
              ),
          )
        : 1,
      noiseEnv: 1,
      noiseMul: recipe?.noise ? Math.exp(-1 / Math.max(1, Math.max(0.001, recipe.noise.decay) * this.sampleRate)) : 1,
      breathEnv: 1,
      breathMul: recipe?.breath ? Math.exp(-1 / Math.max(1, Math.max(0.05, recipe.breath.decay) * this.sampleRate)) : 1,
      breathPhase: 0,
      breathLow: 0,
      outL: 0,
      outR: 0,
    };
  }

  private vibratoOf(voice: MusicVoice, duration: number): number {
    const max = voice.vibratoCents ?? 6;
    if (max <= 0) return 0;
    return duration >= 0.7 ? max : Math.min(max, 2.5);
  }

  private excite(period: number, recipe: InstrumentRecipe): Float32Array {
    const spec = recipe.string!;
    const rng = createRng(`string:${recipe.baseMidi}:${period}`);
    const coef = 0.15 + 0.8 * Math.max(0, Math.min(1, spec.bright));
    const line = new Float32Array(period);
    let low = 0;
    for (let i = 0; i < period; i++) {
      low += (rng.signed() - low) * coef;
      line[i] = low;
    }
    return line;
  }

  private biquad(bandHz: number, bandQ: number) {
    const w0 = (TAU * Math.max(40, Math.min(this.sampleRate * 0.45, bandHz))) / this.sampleRate;
    const alpha = Math.sin(w0) / (2 * Math.max(0.3, Math.min(12, bandQ)));
    const a0 = 1 + alpha;
    return {
      x1: 0,
      x2: 0,
      y1: 0,
      y2: 0,
      b0: alpha / a0,
      b2: -alpha / a0,
      a1: (-2 * Math.cos(w0)) / a0,
      a2: (1 - alpha) / a0,
    };
  }

  /** 一个样本：结果写进 `voice.outL/outR`。所有状态都在 voice 上，不分配内存。 */
  private tick(voice: VoiceState, local: number): void {
    const sr = this.sampleRate;
    const recipe = voice.recipe;
    const env = voice.voice.envelope;
    const body = voice.bodyFrames;
    const attack = voice.attackFrames;
    const decay = voice.decayFrames;
    const sustain = voice.sustain;

    // ADSR：与 sampler 的 envelopeAt 同一条曲线。
    let envelope: number;
    if (local < attack) envelope = local / attack;
    else if (local < attack + decay) envelope = 1 - (1 - sustain) * ((local - attack) / decay);
    else if (local < body) envelope = sustain;
    else envelope = sustain * Math.max(0, 1 - (local - body) / voice.releaseFrames);
    if (envelope <= 0) {
      voice.outL = 0;
      voice.outR = 0;
      return;
    }

    const t = local / sr;
    // 颤音是低频正弦：只有带 vibrato 的音色才付这份钱。
    const vibrato = voice.vibratoCents > 0
      ? 1 + (voice.vibratoCents / 1200) * Math.min(1, t / 0.3) * fastSin(((5.2 * t) % 1 + 1) % 1)
      : 1;

    if (!recipe) {
      // 没有乐器的音色走旧振荡器路径：正弦 + 一阶低通。
      const carrier = voice.layers[0]!.fmCarrier + (midiToHz(voice.note.midi) * vibrato) / sr;
      voice.layers[0]!.fmCarrier = carrier >= 1 ? carrier - 1 : carrier;
      voice.lp1 += (fastSin(voice.layers[0]!.fmCarrier) - voice.lp1) * voice.lpCoef;
      const value = voice.lp1 * envelope * voice.amp;
      voice.outL = value * voice.layers[0]!.gainL;
      voice.outR = value * voice.layers[0]!.gainR;
      return;
    }

    const sweep = recipe.sweep
      ? Math.pow(2, (recipe.sweep.semitones * Math.exp(-t / recipe.sweep.seconds)) / 12)
      : 1;
    const baseHz = midiToHz(voice.note.midi) * vibrato * sweep;
    const ramp = Math.min(1, t / Math.max(0.0005, recipe.attack));

    let mono = 0;

    if (recipe.kernel === "fm" && recipe.fm) {
      const spec = recipe.fm;
      const layer = voice.layers[0]!;
      const carrier = layer.fmCarrier + baseHz / sr;
      layer.fmCarrier = carrier >= 1 ? carrier - 1 : carrier;
      const mod = layer.fmMod + (baseHz * spec.ratio) / sr;
      layer.fmMod = mod >= 1 ? mod - 1 : mod;
      layer.fmIndexEnv = layer.fmIndexEnv! * layer.fmIndexMul!;
      const index = (spec.indexFloor ?? 0) + spec.index * (layer.fmIndexEnv ?? 0);
      let phase = layer.fmCarrier + index * fastSin(layer.fmMod);
      phase -= Math.floor(phase);
      mono = fastSin(phase);
      // FM 的衰减写在 recipe.decay 上，不叠 ADSR 的 sustain（铜管的"亮起来再暗"就是它）
      voice.decayEnv *= voice.decayMul;
      mono *= voice.decayEnv * ramp;
    } else if (recipe.kernel === "string" && recipe.string) {
      const damping = recipe.string.damping;
      for (const layer of voice.layers) {
        if (!layer.ks || layer.ks.length === 0) continue;
        const current = layer.ks[layer.ksIndex]!;
        layer.ks[layer.ksIndex] = 0.5 * (current + layer.ksPrev) * damping;
        layer.ksPrev = current;
        layer.ksIndex = (layer.ksIndex + 1) % layer.ks.length;
        mono += current;
      }
      voice.decayEnv *= voice.decayMul;
      mono *= ramp * voice.decayEnv;
    } else {
      // additive：分音按频率比叠加，各自指数衰减（衰减系数是乘出来的，不再逐样本 exp）。
      // 有 `driftHz` 的音色多一路微失谐、增益 0.38、初相 0.25 的分音——
      // 烘焙版就是靠它做"拍频呼吸"，少了它长音会明显变薄。
      const partials = recipe.partials ?? [];
      const drift = recipe.driftHz ?? 0;
      const nyquist = sr * 0.45;
      for (const layer of voice.layers) {
        const freq = baseHz * layer.ratio;
        let sum = 0;
        const phases = layer.phases;
        const envs = layer.partialEnv;
        const muls = layer.partialMul;
        for (let p = 0; p < partials.length; p++) {
          const partial = partials[p]!;
          const partialHz = freq * partial.ratio;
          if (partialHz >= nyquist) {
            envs[p] = 0;
            continue;
          }
          const mainIndex = p * 2;
          const mainPhase = phases[mainIndex]! + partialHz / sr;
          phases[mainIndex] = mainPhase >= 1 ? mainPhase - 1 : mainPhase;
          const level = envs[p]!;
          if (level > 1e-7) sum += fastSin(mainPhase) * level;
          if (drift > 0) {
            const driftIndex = mainIndex + 1;
            const driftPhase = phases[driftIndex]! + (partialHz + drift) / sr;
            phases[driftIndex] = driftPhase >= 1 ? driftPhase - 1 : driftPhase;
            sum += fastSin(driftPhase) * level * 0.38;
          }
          envs[p] = level * muls[p]!;
        }
        mono += sum / 1.38;
      }
      mono *= ramp;
    }

    // 击弦噪声（每个音符只有起振一小段）
    if (voice.noiseState && recipe.noise) {
      const ns = voice.noiseState;
      const white = nextNoise(voice);
      const y0 = ns.b0 * white + ns.b2 * ns.x2 - ns.a1 * ns.y1 - ns.a2 * ns.y2;
      ns.x2 = ns.x1;
      ns.x1 = white;
      ns.y2 = ns.y1;
      ns.y1 = y0;
      voice.noiseEnv *= voice.noiseMul;
      mono += y0 * recipe.noise.gain * voice.noiseEnv;
    }

    // 持续气声（长笛/人声的气口）
    if (recipe.breath) {
      const white = nextNoise(voice);
      voice.breathLow += (white - voice.breathLow) * 0.08;
      voice.breathEnv *= voice.breathMul;
      mono += voice.breathLow * recipe.breath.gain * voice.breathEnv;
    }

    // 音色低通（1/2 阶），系数在起音时算一次
    voice.lp1 += (mono - voice.lp1) * voice.recipeCoef;
    let shaped = voice.lp1;
    if (voice.lowpass2) {
      voice.lp2 += (shaped - voice.lp2) * voice.recipeCoef;
      shaped = voice.lp2;
    }

    const value = shaped * envelope * voice.amp;
    voice.outL = value * voice.layers[0]!.gainL;
    voice.outR = value * voice.layers[0]!.gainR;
  }
}

/**
 * 相位表：每个分音两个槽（主路 + 拍频路），拍频路初相 0.25——
 * 两路同时起振会在第一个周期里叠出一记"咔"，烘焙版也是这么错开的。
 */
function initPhases(count: number, driftHz: number, offset: number): Float64Array {
  const phases = new Float64Array(Math.max(2, count * 2));
  for (let i = 0; i < count; i++) phases[i * 2] = offset;
  if (driftHz > 0) {
    for (let i = 0; i < count; i++) phases[i * 2 + 1] = 0.25;
  }
  return phases;
}

/** 噪声种子：把一个字符串折成 xorshift 的初态，之后逐样本推进（O(1)）。 */
function seedOf(seed: string): number {
  let state = 0x9e3779b9;
  for (let i = 0; i < seed.length; i++) state = (state ^ seed.charCodeAt(i)) * 0x85ebca6b;
  return (state >>> 0) || 1;
}

/** 确定性白噪：同一音符每次得到同一段噪声，循环重复也一致。 */
function nextNoise(voice: VoiceState): number {
  let state = voice.noiseSeed;
  state ^= state << 13;
  state >>>= 0;
  state ^= state >>> 17;
  state ^= state << 5;
  state >>>= 0;
  voice.noiseSeed = state;
  return (state / 0xffffffff) * 2 - 1;
}

/**
 * Schroeder 混响的流式版本：6 梳状 + 2 全通 + 2.5kHz 低通，状态跨块保留。
 * 与 `reverbWet` 同一套延迟时间与反馈，只是不再需要"整段缓冲区"。
 */
class ReverbState {
  readonly bytes: number;
  private readonly feedback: number;
  private readonly dampCoef = 0.3;
  private readonly combs: Array<{ line: Float32Array; index: number; damp: number }>[] = [];
  private readonly allpass: Array<{ line: Float32Array; index: number }>[] = [];
  private readonly lpCoef: number;
  private lp = [0, 0];
  /** 这次 `step` 的湿声（读它，而不是每样本返回一个元组）。 */
  lastL = 0;
  lastR = 0;

  constructor(decay: number, sampleRate: number) {
    this.feedback = Math.max(0.4, Math.min(0.85, 0.55 + Math.min(1, decay / 5) * 0.3));
    const bases = [0.0231, 0.0277, 0.0313, 0.0349, 0.0397, 0.0437];
    let bytes = 0;
    for (let variant = 0; variant < 2; variant++) {
      const skew = variant === 0 ? 0 : 0.00073 * variant;
      const combs = bases.map((base) => {
        const delay = Math.max(1, Math.round((base + skew) * sampleRate));
        bytes += delay * 4;
        return { line: new Float32Array(delay), index: 0, damp: 0 };
      });
      const passes = [0.005, 0.0017].map((base) => {
        const delay = Math.max(1, Math.round((base + skew * 0.5) * sampleRate));
        bytes += delay * 4;
        return { line: new Float32Array(delay), index: 0 };
      });
      this.combs.push(combs);
      this.allpass.push(passes);
    }
    this.lpCoef = 1 - Math.exp((-TAU * 2500) / sampleRate);
    this.bytes = bytes;
  }

  reset(): void {
    for (const combs of this.combs) for (const comb of combs) { comb.line.fill(0); comb.index = 0; comb.damp = 0; }
    for (const passes of this.allpass) for (const pass of passes) { pass.line.fill(0); pass.index = 0; }
    this.lp = [0, 0];
  }

  step(left: number, right: number): void {
    const input = [left, right];
    const out: [number, number] = [0, 0];
    for (let variant = 0; variant < 2; variant++) {
      const combs = this.combs[variant]!;
      let wet = 0;
      for (const comb of combs) {
        const delayed = comb.line[comb.index]!;
        comb.damp += (delayed - comb.damp) * this.dampCoef;
        comb.line[comb.index] = input[variant]! + comb.damp * this.feedback;
        comb.index = (comb.index + 1) % comb.line.length;
        wet += delayed / combs.length;
      }
      const g = 0.7;
      for (const pass of this.allpass[variant]!) {
        const delayed = pass.line[pass.index]!;
        pass.line[pass.index] = wet + delayed * g;
        pass.index = (pass.index + 1) % pass.line.length;
        wet = delayed - wet * g;
      }
      this.lp[variant]! += (wet - this.lp[variant]!) * this.lpCoef;
      out[variant] = this.lp[variant]!;
    }
    this.lastL = out[0]!;
    this.lastR = out[1]!;
  }
}
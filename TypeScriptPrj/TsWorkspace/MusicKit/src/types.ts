/**
 * MusicKit 的声明层：只描述"音乐长什么样"，不描述"怎么发声"。
 *
 * 与 AudioKit 的分工：AudioKit 处理 0.1–0.4s 的瞬态音效（材质/距离感），
 * MusicKit 处理"时间轴上的音高"（音阶/节拍/乐句/层）。两者共用同一套思路：
 * 配方是纯数据，产物由构建期烘焙，运行时不解释音符。
 *
 * 音高一律用**音级度数**（degree）而不是硬编码 Hz：0 = 主音，1 = 音阶第二个音，
 * 负数与大于音阶长度的度数自动跨八度。换调、换调式只改 track.key，
 * pattern 数据一个字节都不用动。
 */

export type Wave = "sine" | "triangle" | "saw" | "square";

/** ADSR（秒；sustain 是 0..1 的比例）。 */
export interface Envelope {
  attack: number;
  decay: number;
  sustain: number;
  release: number;
}

export interface FilterSpec {
  type: "low" | "high";
  /** 基准截止频率（Hz）。 */
  freq: number;
  /** 包络对截止的提升倍率上限：0 = 不调制，3 = 最高推到 4×。 */
  env?: number;
}

/** 音色：一个音符怎么发声。与 SFX 的 VoiceSpec 同构，但多了音高与包络。 */
export interface MusicVoice {
  id: string;
  wave: Wave;
  /** 固定移调（音分），用于同一波形做出高低不同的乐器。 */
  detune?: number;
  envelope: Envelope;
  filter?: FilterSpec;
  /** 叠加的谐波数（1 = 纯基波）。给方波/锯齿加奇次谐波会更"乐器"而不"电子"。 */
  harmonics?: number;
  /** 每个音符的确定性失谐（音分）；0 = 完全稳定。 */
  humanizeCents?: number;
  /** 噪声型（打击乐）：衰减秒数与带通中心；给了就忽略 wave。 */
  noise?: { decay: number; bandHz: number; bandQ?: number };
  gain?: number;
}

/**
 * 一个音符。`degree` 与 `midi` 二选一：degree 走调式解析，midi 是绝对音高
 * （噪声打击乐两者都可省，只当触发点）。
 */
export interface NoteEvent {
  /** 网格步号（0 起）。 */
  step: number;
  degree?: number;
  midi?: number;
  /**
   * 八度偏移（八度为单位，正数向上）。`degree` 是相对主音的音级，
   * 主音本身在低音区，铺底/旋律必须靠这个字段离开贝斯音域，
   * 否则整首曲子的"旋律"会全部落在 41–100Hz，听起来只有嗡嗡声。
   */
  octave?: number;
  /** 力度 0..1，默认 0.8。 */
  vel?: number;
  /** 时值（步）；缺省 1 步。 */
  len?: number;
  /** 命中概率 0..1；缺省 1。用命名流判定，同种子同结果。 */
  prob?: number;
}

export interface Pattern {
  id: string;
  /** 每小节细分（16 = 十六分音符网格）。 */
  division: number;
  /** 本 pattern 占几小节；缺省 1。 */
  bars?: number;
  voice: string;
  steps: NoteEvent[];
  /** 每重复一次整体位移的步数，用于切分；缺省 0。 */
  shift?: number;
}

/** 某层在哪些小节播放哪个 pattern。 */
export interface StemPatternRef {
  pattern: string;
  /** 起始小节（含）与结束小节（不含），0 起。 */
  from: number;
  to: number;
  /** 固定移调（音级度数），用于同一 pattern 在不同段落升高八度。 */
  transpose?: number;
  gain?: number;
}

export interface StemSpec {
  id: string;
  patterns: readonly StemPatternRef[];
  gain?: number;
}

export interface MusicTrack {
  schema: "music-track/v1";
  id: string;
  bpm: number;
  bars: number;
  beatsPerBar: number;
  key: { root: number; scale: ScaleName };
  stems: readonly StemSpec[];
  /** 混响；不传或 null 为关。 */
  reverb?: { seconds: number; decay: number; wet: number } | null;
  /**
   * 归一作用在**混音总和**上，不逐层做：逐层按峰值归一会把打击层的 RMS
   * 压得比持续层低一大截（实测差 9.6dB），听感上鼓就"消失"了。
   * 缺省 { mode: 'peak', targetDb: -1 }。
   */
  normalize?: { mode: "peak" | "rms"; targetDb: number };
}

export type ScaleName = "minorPentatonic" | "minor" | "major" | "dorian" | "phrygian";

export interface MusicLibrary {
  patterns: Record<string, Pattern>;
  voices: Record<string, MusicVoice>;
}

export interface ScheduledNote {
  start: number;
  duration: number;
  midi: number;
  velocity: number;
  voiceId: string;
  /** 该音符的确定性种子：同曲同层同 pattern 同小节只会得到同一序列。 */
  seed: string;
}

export interface StemStat {
  id: string;
  samples: number;
  peakDb: number;
  rmsDb: number;
  /** 只在"有信号"的窗口上统计的 RMS：稀疏层（只在前半段出现的旋律）不会被静音段拖低。 */
  activeRmsDb: number;
  /** 首尾样本差：反映循环点是否有台阶。 */
  edgeJump: number;
  /** 直流偏移绝对值。 */
  dcOffset: number;
  /** 零交叉率估算的频谱重心（Hz），只做"糊不糊"的粗判。 */
  centroidHz: number;
}

export interface RenderResult {
  trackId: string;
  sampleRate: number;
  /** 每层样本数（= 整小节长度，tail 已折回头部）。 */
  length: number;
  loopSeconds: number;
  stems: Record<string, Float32Array>;
  stats: Record<string, StemStat>;
}

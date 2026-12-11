/**
 * 采样乐器：构建期"录"一遍 one-shot，运行期按音高变速播放。
 *
 * 为什么不是真采样：项目里没有任何授权采样库，网上下载的又说不清版权。
 * 所以这里用**离线合成**把 one-shot 烘出来——分音（partial）带各自的衰减、
 * 击弦噪声、低通、轻微拍频——然后当作采样使用。
 *
 * 这样做的两个好处：
 * 1. 音色比"3 个谐波的振荡器"厚得多：pad 有 6 个分音、拨弦有击弦噪声、
 *    钟琴有非整数分音（2.76×），这些是不可能靠一个 saw + 低通做出来的；
 * 2. 采样器的接口是真的：以后拿到授权采样，只要把 `getBank()` 换成读 WAV，
 *    上层（pattern/track/烘焙/播放）一个字节都不用改。
 *
 * 生成是确定性的（固定种子、无随机），所以构建与核对两侧拿到同一份 bank。
 */

export interface SampleBank {
  id: string;
  /** one-shot 录制时的音高（MIDI）：播放时按 `2^((midi-baseMidi)/12)` 变速。 */
  baseMidi: number;
  sampleRate: number;
  /** 单声道 one-shot；立体声由 `stack` 在渲染时铺开。 */
  data: Float32Array;
  /** 力度层：soft 只用于弱奏，音色更暗。 */
  layer: VelocityLayer;
}

/** 力度层：同一音高录两遍——弱奏暗、强奏亮，这才是"会呼吸"的乐器。 */
export type VelocityLayer = "soft" | "hard";

interface Partial {
  /** 相对基频的倍数；非整数比 = 金属/钟琴类音色。 */
  ratio: number;
  gain: number;
  /** 该分音的衰减时间常数（秒）：高次分音衰减更快，这是"自然"的关键。 */
  decay: number;
}

/**
 * 合成内核：一件"乐器" = 内核 + 参数，而不是一堆手写振荡器。
 *
 * - `additive`：分音叠加（现在的默认）。适合能写成"频率比 + 衰减"的东西：
 *   贝斯、铺底、拨弦、马林巴、钟琴、鼓。
 * - `fm`：两算子调频。载波 + 调制器，调制指数随时间衰减——电钢琴的"木质敲击感"、
 *   铜管的"亮起来再暗下去"、金属钟的泛音簇，添加剂做不出来，FM 一个指数就够。
 * - `string`：Karplus–Strong 弦。激励噪声进延迟线，反馈里做低通——
 *   真实的弦是"泛音按频率依次衰减"，不是一组各自衰减的正弦，所以听起来像"木头"。
 */
export type SynthKernel = "additive" | "fm" | "string";

interface InstrumentRecipe {
  baseMidi: number;
  kernel?: SynthKernel;
  /**
   * 音区（相对 baseMidi 的半音偏移）。采样器按"离音符最近的那个音区"取 bank：
   * 一个 one-shot 硬撑三个八度会变成花栗鼠/闷罐，三个音区各录一遍就没有这个问题。
   */
  zones?: readonly number[];
  seconds: number;
  attack: number;
  partials?: readonly Partial[];
  /** FM 参数：`ratio` 调制比、`index` 起始调制指数、`indexDecay` 指数衰减秒数。 */
  fm?: { ratio: number; index: number; indexDecay: number; indexFloor?: number };
  /** 弦参数：`damping` 反馈低通系数（越接近 1 越"亮"）、`bright` 激励亮度 0..1。 */
  string?: { damping: number; bright: number };
  /** 击弦/气声噪声：给拨弦、镲片一点"起振毛刺"。 */
  noise?: { gain: number; decay: number; bandHz: number; bandQ: number };
  /** 持续气声（长笛/人声的气口）：和 noise 不同，它在整个音上都在，不是只有起振。 */
  breath?: { gain: number; bandHz: number; bandQ: number; decay: number };
  /** 输出低通（Hz）：分音再多，最后都要收在可听频段里。 */
  lowpass: number;
  /**
   * 低通阶数：1 = 一阶（−6dB/oct，保留"毛刺"），2 = 两阶（−12dB/oct，铺底/贝斯用）。
   * 一阶低通压不住 4k 以上的分音，这是上一版 menu 还偏亮的真正原因。
   */
  slope?: number;
  /** 起音瞬间的音高滑落（半音、秒）：底鼓的"咚"就是靠这个。 */
  sweep?: { semitones: number; seconds: number };
  /** 轻微拍频（Hz）：让长音"活"起来，不是死正弦。 */
  driftHz?: number;
  /** 幅度衰减（秒）。additive 用分音各自的 decay，fm/string 用这个。 */
  decay?: number;
}

const ZONES: readonly number[] = [-12, 0, 12];

const RECIPES: Record<string, InstrumentRecipe> = {
  // 贝斯：基频 + 2/3/4 次分音，低通 700，衰减 1.6s——低音要有"体"但不能糊
  bass: {
    baseMidi: 40,
    zones: ZONES,
    seconds: 2.2,
    attack: 0.012,
    partials: [
      { ratio: 1, gain: 1, decay: 1.5 },
      { ratio: 2, gain: 0.42, decay: 0.9 },
      { ratio: 3, gain: 0.16, decay: 0.55 },
      { ratio: 4, gain: 0.07, decay: 0.35 },
    ],
    lowpass: 700,
    slope: 2,
    driftHz: 0.7,
  },
  // 铺底：6 个分音、慢起振 0.35s、低通 1300，靠 0.4Hz 拍频制造"呼吸"
  pad: {
    baseMidi: 57,
    zones: ZONES,
    seconds: 4,
    attack: 0.35,
    partials: [
      { ratio: 1, gain: 0.9, decay: 3.6 },
      { ratio: 2, gain: 0.5, decay: 3.2 },
      { ratio: 3, gain: 0.3, decay: 2.6 },
      { ratio: 4, gain: 0.18, decay: 2.2 },
      { ratio: 5, gain: 0.1, decay: 1.6 },
      { ratio: 6, gain: 0.06, decay: 1.2 },
    ],
    lowpass: 1200,
    slope: 2,
    driftHz: 0.4,
  },
  // 拨弦：快起振 + 击弦噪声，衰减 0.9s
  pluck: {
    baseMidi: 64,
    zones: ZONES,
    seconds: 1.4,
    attack: 0.004,
    partials: [
      { ratio: 1, gain: 1, decay: 0.95 },
      { ratio: 2, gain: 0.5, decay: 0.55 },
      { ratio: 3, gain: 0.26, decay: 0.35 },
      { ratio: 4, gain: 0.13, decay: 0.22 },
      { ratio: 5, gain: 0.06, decay: 0.15 },
    ],
    noise: { gain: 0.18, decay: 0.012, bandHz: 2600, bandQ: 1.1 },
    lowpass: 2600,
  },
  // 钟琴：非整数分音（2.76×、5.4×）才是"金属"，整数比只会像风琴
  bell: {
    baseMidi: 76,
    zones: ZONES,
    seconds: 3.2,
    attack: 0.006,
    partials: [
      { ratio: 1, gain: 1, decay: 2.6 },
      { ratio: 2.76, gain: 0.32, decay: 1.5 },
      { ratio: 5.4, gain: 0.14, decay: 0.8 },
    ],
    lowpass: 4200,
  },
  // 底鼓：音高从 +14 半音滑落 60ms，加一点点低频噪声当"风"
  kick: {
    baseMidi: 36,
    seconds: 0.55,
    attack: 0.002,
    partials: [{ ratio: 1, gain: 1, decay: 0.22 }],
    noise: { gain: 0.22, decay: 0.05, bandHz: 120, bandQ: 1.2 },
    lowpass: 1600,
    slope: 2,
    sweep: { semitones: 14, seconds: 0.06 },
  },
  // 镲片：纯噪声，带通 7kHz，衰减 0.09s
  hat: {
    baseMidi: 84,
    seconds: 0.22,
    attack: 0.001,
    partials: [],
    noise: { gain: 1, decay: 0.055, bandHz: 7000, bandQ: 1.4 },
    lowpass: 11000,
  },
  // ---- 以下是对"全是电子乐"的回应：把音色从 6 件扩成 20 件 ----------------
  // 低音提琴式的 sub：只有一个分音，靠低通收干净。给潜行段用，不要"弹"。
  sub: {
    baseMidi: 36,
    zones: ZONES,
    seconds: 3,
    attack: 0.03,
    partials: [
      { ratio: 1, gain: 1, decay: 2.6 },
      { ratio: 2, gain: 0.12, decay: 1.2 },
    ],
    lowpass: 200,
    slope: 2,
    decay: 2.4,
  },
  // 电贝斯：分音更满、带一点指板噪声，比 bass 更"有品"
  pick: {
    baseMidi: 40,
    zones: ZONES,
    seconds: 2,
    attack: 0.008,
    partials: [
      { ratio: 1, gain: 1, decay: 1.6 },
      { ratio: 2, gain: 0.55, decay: 1.1 },
      { ratio: 3, gain: 0.34, decay: 0.7 },
      { ratio: 4, gain: 0.22, decay: 0.5 },
      { ratio: 5, gain: 0.14, decay: 0.34 },
      { ratio: 6, gain: 0.08, decay: 0.24 },
    ],
    noise: { gain: 0.08, decay: 0.02, bandHz: 3200, bandQ: 1.2 },
    lowpass: 2200,
    slope: 2,
    driftHz: 0.5,
  },
  // 弦乐群：10 个整数分音按 1/n 衰减 = 锯齿的频谱，但每个分音有自己的衰减
  // 与 0.3Hz 拍频，所以是"一群人拉"而不是一台锯齿合成器。
  string: {
    baseMidi: 57,
    zones: ZONES,
    seconds: 4.5,
    attack: 0.28,
    partials: [
      { ratio: 1, gain: 1, decay: 4 },
      { ratio: 2, gain: 0.5, decay: 3.6 },
      { ratio: 3, gain: 0.34, decay: 3.2 },
      { ratio: 4, gain: 0.25, decay: 2.9 },
      { ratio: 5, gain: 0.2, decay: 2.6 },
      { ratio: 6, gain: 0.16, decay: 2.3 },
      { ratio: 7, gain: 0.09, decay: 2 },
      { ratio: 8, gain: 0.06, decay: 1.8 },
    ],
    lowpass: 2000,
    slope: 2,
    driftHz: 0.3,
  },
  // 人声：共振峰（F1≈520 / F2≈1500 / F3≈2600）靠给这些频段附近的分音加权，
  // 外加持续气声。它不是"啊"声，但听感上离"有人在哼"比锯齿近得多。
  choir: {
    baseMidi: 55,
    zones: ZONES,
    seconds: 4.5,
    attack: 0.42,
    partials: [
      { ratio: 1, gain: 0.8, decay: 4 },
      { ratio: 2, gain: 0.55, decay: 3.6 },
      { ratio: 3, gain: 0.62, decay: 3.4 },
      { ratio: 4, gain: 0.3, decay: 3 },
      { ratio: 5, gain: 0.26, decay: 2.6 },
      { ratio: 6, gain: 0.34, decay: 2.4 },
      { ratio: 7, gain: 0.16, decay: 2 },
      { ratio: 8, gain: 0.1, decay: 1.8 },
      { ratio: 9, gain: 0.12, decay: 1.6 },
    ],
    breath: { gain: 0.1, bandHz: 900, bandQ: 1.1, decay: 3.2 },
    lowpass: 2000,
    slope: 2,
    driftHz: 0.25,
  },
  // 木吉他：Karplus–Strong。听感上"木头"的关键是泛音按频率依次衰减，
  // 一组各自衰减的正弦永远做不出这个。
  guitar: {
    baseMidi: 52,
    zones: ZONES,
    kernel: "string",
    seconds: 2.6,
    attack: 0.003,
    string: { damping: 0.9968, bright: 0.72 },
    noise: { gain: 0.2, decay: 0.012, bandHz: 3200, bandQ: 1.1 },
    lowpass: 4200,
    decay: 2.2,
  },
  // 电钢琴：两算子 FM。调制指数 2.6 快速衰减到 0.15——起音有"木槌"的亮，
  // 尾音只剩圆的正弦。这是 80 年代所有抒情曲的那台琴。
  ep: {
    baseMidi: 60,
    zones: ZONES,
    kernel: "fm",
    seconds: 3.4,
    attack: 0.004,
    fm: { ratio: 1, index: 2.2, indexDecay: 0.28, indexFloor: 0.15 },
    lowpass: 4000,
    decay: 2.8,
  },
  // 马林巴：非整数分音 3.93× / 9.2× + 一点槌头噪声，衰减 0.5s
  marimba: {
    baseMidi: 60,
    zones: ZONES,
    seconds: 1.8,
    attack: 0.003,
    partials: [
      { ratio: 1, gain: 1, decay: 0.5 },
      { ratio: 3.93, gain: 0.28, decay: 0.22 },
      { ratio: 9.2, gain: 0.1, decay: 0.1 },
    ],
    noise: { gain: 0.12, decay: 0.01, bandHz: 1800, bandQ: 1.2 },
    lowpass: 5200,
  },
  // 长笛：几乎只有基波 + 三倍泛音，靠持续气声（breath）撑住"有人在吹"
  flute: {
    baseMidi: 69,
    zones: ZONES,
    seconds: 3,
    attack: 0.06,
    partials: [
      { ratio: 1, gain: 1, decay: 2.6 },
      { ratio: 2, gain: 0.26, decay: 2 },
      { ratio: 3, gain: 0.1, decay: 1.4 },
    ],
    breath: { gain: 0.16, bandHz: 1800, bandQ: 1.1, decay: 1.8 },
    lowpass: 4200,
    driftHz: 0.4,
    decay: 2.4,
  },
  // 铜管：上分音多且衰减慢（0.5s 以上），起音带一点气声"齿音"。
  // 全部整数分音 + 高次不快速衰减 = 亮而不刺的"铜"。
  brass: {
    baseMidi: 55,
    zones: ZONES,
    seconds: 2.6,
    attack: 0.035,
    partials: [
      { ratio: 1, gain: 1, decay: 2.2 },
      { ratio: 2, gain: 0.8, decay: 2 },
      { ratio: 3, gain: 0.7, decay: 1.8 },
      { ratio: 4, gain: 0.55, decay: 1.6 },
      { ratio: 5, gain: 0.45, decay: 1.4 },
      { ratio: 6, gain: 0.35, decay: 1.2 },
      { ratio: 7, gain: 0.28, decay: 1 },
      { ratio: 8, gain: 0.2, decay: 0.85 },
      { ratio: 9, gain: 0.15, decay: 0.7 },
    ],
    noise: { gain: 0.1, decay: 0.05, bandHz: 2400, bandQ: 1 },
    lowpass: 3600,
    slope: 2,
  },
  // 军鼓：鼓皮（190Hz 一点）+ 响弦噪声，噪声衰减 0.16s
  snare: {
    baseMidi: 48,
    seconds: 0.5,
    attack: 0.001,
    partials: [{ ratio: 1, gain: 0.42, decay: 0.1 }],
    noise: { gain: 1, decay: 0.16, bandHz: 2200, bandQ: 0.9 },
    lowpass: 8000,
  },
  // 通鼓：音高从 +6 半音滑下去 0.1s，鼓皮低通 900
  tom: {
    baseMidi: 45,
    seconds: 0.8,
    attack: 0.002,
    partials: [{ ratio: 1, gain: 1, decay: 0.32 }],
    noise: { gain: 0.14, decay: 0.04, bandHz: 420, bandQ: 1.2 },
    lowpass: 1600,
    slope: 2,
    sweep: { semitones: 6, seconds: 0.1 },
  },
  // 鼓边：两声极短的分音 + 高频噪声，用来做潜行段的"点数"
  rim: {
    baseMidi: 62,
    seconds: 0.2,
    attack: 0.0005,
    partials: [
      { ratio: 1, gain: 0.36, decay: 0.035 },
      { ratio: 3.4, gain: 0.24, decay: 0.025 },
    ],
    noise: { gain: 0.6, decay: 0.018, bandHz: 3200, bandQ: 1.1 },
    lowpass: 7000,
  },
  // 沙锤：高通噪声（带通 7.8k、很窄），0.05s
  shaker: {
    baseMidi: 80,
    seconds: 0.24,
    attack: 0.001,
    partials: [],
    noise: { gain: 1, decay: 0.05, bandHz: 7800, bandQ: 1.9 },
    lowpass: 12000,
  },
  // 叮叮镲：金属分音（2.76× / 5.4× / 8.1×）+ 长噪声，1.6s 才落
  ride: {
    baseMidi: 82,
    seconds: 2.2,
    attack: 0.001,
    partials: [
      { ratio: 1, gain: 0.32, decay: 1.4 },
      { ratio: 2.76, gain: 0.28, decay: 1.1 },
      { ratio: 5.4, gain: 0.22, decay: 0.85 },
      { ratio: 8.1, gain: 0.15, decay: 0.6 },
    ],
    noise: { gain: 0.5, decay: 0.5, bandHz: 6500, bandQ: 2 },
    lowpass: 11000,
  },
};

const TAU = Math.PI * 2;
const cache = new Map<string, SampleBank | null>();

export function instrumentIds(): string[] {
  return Object.keys(RECIPES);
}

/**
 * 音色配方（只读）。流式合成器需要按采样点自己算，不能再吃 one-shot；
 * 但它必须吃**同一张配方**，否则"烘焙版"和"流式版"就是两件乐器。
 */
export function instrumentRecipe(id: string): Readonly<InstrumentRecipe> | undefined {
  return RECIPES[id];
}

export type { InstrumentRecipe };


/** 取（或构建）某个音区 + 力度层的 one-shot；未知乐器返回 null，由调用方回落旧路径。 */
export function getBank(
  instrument: string,
  sampleRate: number,
  midi?: number,
  layer: VelocityLayer = "hard",
): SampleBank | null {
  const recipe = RECIPES[instrument];
  if (!recipe) return null;
  const zone = nearestZone(recipe, midi);
  const key = `${instrument}@${sampleRate}#${zone}#${layer}`;
  const cached = cache.get(key);
  if (cached !== undefined) return cached;

  const bank = bake(instrument, recipe, sampleRate, zone, layer);
  cache.set(key, bank);
  return bank;
}

function nearestZone(recipe: InstrumentRecipe, midi: number | undefined): number {
  const zones = recipe.zones;
  if (!zones || midi === undefined) return recipe.baseMidi;
  let best = recipe.baseMidi + (zones[0] ?? 0);
  let bestDistance = Infinity;
  for (const offset of zones) {
    const zone = recipe.baseMidi + offset;
    const distance = Math.abs(midi - zone);
    if (distance < bestDistance) {
      bestDistance = distance;
      best = zone;
    }
  }
  return best;
}

function bake(
  id: string,
  recipe: InstrumentRecipe,
  sampleRate: number,
  baseMidi: number,
  layer: VelocityLayer,
): SampleBank {
  const baseHz = 440 * Math.pow(2, (baseMidi - 69) / 12);
  const data = renderKernel(id, recipe, sampleRate, baseHz, layer === "soft")!;
  return { id, baseMidi, sampleRate, data, layer };
}

/**
 * 内核真值：按**真实音高**直接算一个音（不经过 bank 变速）。
 *
 * bank 是"录一个音区、播放时变速"的采样器思路，变速会连带拉伸衰减时间——
 * 例如人声 baseMidi 55 弹 midi 52 时衰减会被拉长 19%。流式合成器逐音现算，
 * 没有这个偏差，所以校验流式必须拿这个函数当真值，而不是拿 bank。
 */
export function renderInstrumentNote(
  id: string,
  sampleRate: number,
  hz: number,
  soft = false,
  seconds?: number,
): Float32Array | null {
  const recipe = RECIPES[id];
  if (!recipe) return null;
  return renderKernel(id, recipe, sampleRate, hz, soft, seconds ?? recipe.seconds);
}

/** 内核本体：分音 / FM / 弦 + 噪声 + 气声 + 低通 + 尾部淡出 + 峰值归一到 0.9。 */
function renderKernel(
  id: string,
  recipe: InstrumentRecipe,
  sampleRate: number,
  baseHz: number,
  soft: boolean,
  seconds = recipe.seconds,
): Float32Array {
  const frames = Math.max(1, Math.round(seconds * sampleRate));
  const data = new Float32Array(frames);
  // 弱奏层：高次分音收 28%、输出低通降 18%、噪声减 30%——不是"音量小一点"，
  // 是"同一件乐器用更小的力气拉"，频谱重心确实更低。
  const lowpassHz = recipe.lowpass * (soft ? 0.82 : 1);
  const noiseGain = recipe.noise ? recipe.noise.gain * (soft ? 0.7 : 1) : 0;

  if (recipe.kernel === "fm" && recipe.fm) {
    renderFm(data, recipe, sampleRate, baseHz, soft);
  } else if (recipe.kernel === "string" && recipe.string) {
    renderString(data, recipe, sampleRate, baseHz);
  } else {
    renderAdditive(data, recipe, sampleRate, baseHz, soft);
  }

  if (recipe.noise) {
    const spec = recipe.noise;
    const rng = createSeed(id);
    const w0 = (TAU * Math.min(spec.bandHz, sampleRate * 0.45)) / sampleRate;
    const alpha = Math.sin(w0) / (2 * Math.max(0.3, spec.bandQ));
    const a0 = 1 + alpha;
    const b0 = alpha / a0;
    const b2 = -alpha / a0;
    const a1 = (-2 * Math.cos(w0)) / a0;
    const a2 = (1 - alpha) / a0;
    let x1 = 0;
    let x2 = 0;
    let y1 = 0;
    let y2 = 0;
    for (let i = 0; i < frames; i++) {
      const white = rng();
      const y0 = b0 * white + b2 * x2 - a1 * y1 - a2 * y2;
      x2 = x1;
      x1 = white;
      y2 = y1;
      y1 = y0;
      const t = i / sampleRate;
      data[i] = data[i]! + y0 * noiseGain * Math.min(1, t / 0.0015) * Math.exp(-t / spec.decay);
    }
  }

  // 持续气声：长笛、人声的"气口"。和 noise 的区别是它不只在起振，而是跟着音撑着，
  // 所以听起来是"吹/唱"而不是"敲"。
  if (recipe.breath) {
    const spec = recipe.breath;
    const rng = createSeed(`${id}:breath`);
    const w0 = (TAU * Math.min(spec.bandHz, sampleRate * 0.45)) / sampleRate;
    const alpha = Math.sin(w0) / (2 * Math.max(0.3, spec.bandQ));
    const a0 = 1 + alpha;
    const b0 = alpha / a0;
    const b2 = -alpha / a0;
    const a1 = (-2 * Math.cos(w0)) / a0;
    const a2 = (1 - alpha) / a0;
    let x1 = 0;
    let x2 = 0;
    let y1 = 0;
    let y2 = 0;
    for (let i = 0; i < frames; i++) {
      const white = rng();
      const y0 = b0 * white + b2 * x2 - a1 * y1 - a2 * y2;
      x2 = x1;
      x1 = white;
      y2 = y1;
      y1 = y0;
      const t = i / sampleRate;
      data[i] = data[i]! + y0 * spec.gain * Math.min(1, t / 0.08) * Math.exp(-t / spec.decay);
    }
  }

  // 输出低通 + 末尾 20ms 淡出，避免 one-shot 尾部截断产生"咔"
  const coef = 1 - Math.exp((-TAU * lowpassHz) / sampleRate);
  for (let pass = 0; pass < Math.max(1, recipe.slope ?? 1); pass++) {
    let lp = 0;
    for (let i = 0; i < frames; i++) {
      lp += (data[i]! - lp) * coef;
      data[i] = lp;
    }
  }
  const fade = Math.min(frames, Math.round(0.02 * sampleRate));
  for (let i = 0; i < fade; i++) data[frames - 1 - i] = data[frames - 1 - i]! * (i / fade);

  let peak = 0;
  for (let i = 0; i < frames; i++) peak = Math.max(peak, Math.abs(data[i]!));
  if (peak > 1e-9) {
    const norm = 0.9 / peak;
    for (let i = 0; i < frames; i++) data[i] = data[i]! * norm;
  }

  return data;
}

/** 分音叠加内核：现有 6 件乐器的路径，逻辑与之前完全一致。 */
function renderAdditive(
  data: Float32Array,
  recipe: InstrumentRecipe,
  sampleRate: number,
  baseHz: number,
  soft: boolean,
): void {
  const frames = data.length;
  const upper = soft ? 0.72 : 1;
  for (const partial of recipe.partials ?? []) {
    const freq = baseHz * partial.ratio;
    if (freq >= sampleRate * 0.45) continue;
    // 轻微拍频：第二个分音用**更低的增益**（0.38），这样干涉只会"起伏"不会
    // 完全抵消。等增益叠加会在 1/(2·drift) 秒处出现真正的零点，长音听着像
    // 突然被掐了一下。
    const driftLayers = recipe.driftHz ? [1, 0.38] : [1];
    for (let layer = 0; layer < driftLayers.length; layer++) {
      const drift = layer === 0 ? 0 : (recipe.driftHz ?? 0);
      const shape = partial.ratio > 1 ? upper : 1;
      const gain = (partial.gain * (driftLayers[layer] ?? 1) * shape) / 1.38;
      let phase = layer * 0.25; // 错开初相，避免两路同时起振
      for (let i = 0; i < frames; i++) {
        const t = i / sampleRate;
        const sweep = recipe.sweep
          ? Math.pow(2, (recipe.sweep.semitones * Math.exp(-t / recipe.sweep.seconds)) / 12)
          : 1;
        const f = (freq + drift) * sweep;
        phase += f / sampleRate;
        const env = Math.min(1, t / Math.max(0.0005, recipe.attack)) * Math.exp(-t / partial.decay);
        data[i] = data[i]! + Math.sin(TAU * (phase % 1)) * gain * env;
      }
    }
  }
}

/**
 * 两算子 FM：`sin(2π·fc·t + I(t)·sin(2π·fm·t))`，`I(t)` 从 index 指数衰减到 indexFloor。
 * 音色变化全在 `I` 的衰减里：衰得快 = 木槌/电钢，衰得慢 = 铜管，
 * `ratio` 取非整数 = 金属钟。
 */
function renderFm(
  data: Float32Array,
  recipe: InstrumentRecipe,
  sampleRate: number,
  baseHz: number,
  soft: boolean,
): void {
  const spec = recipe.fm!;
  const frames = data.length;
  const decay = Math.max(0.05, recipe.decay ?? 1.6);
  const carrier = baseHz;
  const modulator = baseHz * spec.ratio;
  const index = spec.index * (soft ? 0.72 : 1);
  const floor = spec.indexFloor ?? 0;
  const attack = Math.max(0.0005, recipe.attack);
  for (let i = 0; i < frames; i++) {
    const t = i / sampleRate;
    const sweep = recipe.sweep
      ? Math.pow(2, (recipe.sweep.semitones * Math.exp(-t / recipe.sweep.seconds)) / 12)
      : 1;
    const modIndex = floor + index * Math.exp(-t / Math.max(0.02, spec.indexDecay));
    const phase = TAU * carrier * sweep * t + modIndex * Math.sin(TAU * modulator * sweep * t);
    const env = Math.min(1, t / attack) * Math.exp(-t / decay);
    data[i] = data[i]! + Math.sin(phase) * env;
  }
}

/**
 * Karplus–Strong 弦：一段激励噪声进延迟线，反馈里取两点平均再乘阻尼。
 * 反馈平均本身就是低通，所以高次泛音先死——这正是"弦"和"一组正弦"的区别。
 */
function renderString(
  data: Float32Array,
  recipe: InstrumentRecipe,
  sampleRate: number,
  baseHz: number,
): void {
  const spec = recipe.string!;
  const frames = data.length;
  const period = Math.max(2, Math.round(sampleRate / baseHz));
  const rng = createSeed(`${recipe.baseMidi}:string:${period}`);
  const line = new Float32Array(period);
  // 激励：白噪先按 bright 做一阶低通；bright 越低，拨弦越"闷"
  const exciteCoef = 0.15 + 0.8 * Math.max(0, Math.min(1, spec.bright));
  let exciteLow = 0;
  for (let i = 0; i < period; i++) {
    const white = rng();
    exciteLow += (white - exciteLow) * exciteCoef;
    line[i] = exciteLow;
  }
  const attack = Math.max(0.0005, recipe.attack);
  const tail = Math.max(0.1, recipe.decay ?? 1.6) * 3;
  let index = 0;
  let previous = 0;
  for (let i = 0; i < frames; i++) {
    const current = line[index]!;
    const next = 0.5 * (current + previous) * spec.damping;
    previous = current;
    line[index] = next;
    index = (index + 1) % period;
    const t = i / sampleRate;
    const env = Math.min(1, t / attack) * Math.exp(-t / tail);
    data[i] = data[i]! + current * env;
  }
}

/** 确定性白噪（xorshift32）：同一乐器每次构建得到同一段噪声。 */
function createSeed(id: string): () => number {
  let state = 0x9e3779b9;
  for (let i = 0; i < id.length; i++) state = (state ^ id.charCodeAt(i)) * 0x85ebca6b;
  state = state >>> 0 || 1;
  return () => {
    state ^= state << 13;
    state >>>= 0;
    state ^= state >>> 17;
    state ^= state << 5;
    state >>>= 0;
    return (state / 0xffffffff) * 2 - 1;
  };
}

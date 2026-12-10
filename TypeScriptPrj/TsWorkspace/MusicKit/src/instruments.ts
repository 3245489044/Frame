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

interface InstrumentRecipe {
  baseMidi: number;
  /**
   * 音区（相对 baseMidi 的半音偏移）。采样器按"离音符最近的那个音区"取 bank：
   * 一个 one-shot 硬撑三个八度会变成花栗鼠/闷罐，三个音区各录一遍就没有这个问题。
   */
  zones?: readonly number[];
  seconds: number;
  attack: number;
  partials: readonly Partial[];
  /** 击弦/气声噪声：给拨弦、镲片一点"起振毛刺"。 */
  noise?: { gain: number; decay: number; bandHz: number; bandQ: number };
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
};

const TAU = Math.PI * 2;
const cache = new Map<string, SampleBank | null>();

export function instrumentIds(): string[] {
  return Object.keys(RECIPES);
}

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
  const frames = Math.max(1, Math.round(recipe.seconds * sampleRate));
  const data = new Float32Array(frames);
  const baseHz = 440 * Math.pow(2, (baseMidi - 69) / 12);
  // 弱奏层：高次分音收 28%、输出低通降 18%、噪声减 30%——不是"音量小一点"，
  // 是"同一件乐器用更小的力气拉"，频谱重心确实更低。
  const soft = layer === "soft";
  const upper = soft ? 0.72 : 1;
  const lowpassHz = recipe.lowpass * (soft ? 0.82 : 1);
  const noiseGain = recipe.noise ? recipe.noise.gain * (soft ? 0.7 : 1) : 0;

  for (const partial of recipe.partials) {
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

  return { id, baseMidi, sampleRate, data, layer };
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

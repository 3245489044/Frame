/**
 * 外观随机域（appearance-v1）—— 贴图反重复的框架级随机总线。
 *
 * 与布局/玩法随机（`createRng` 顺序流 + `RandomLedger`）的区别：
 * - **无状态、按身份派生**：`appearanceHash(identity)` 是纯函数，同身份永远同值，与遍历 / 合并 /
 *   分块顺序无关；不消费任何玩法随机流，也不写账本事件；
 * - **视觉域**：产出只用于相位、翻转、变体索引、逐件色调 / 粗糙度微扰，不参与碰撞 / 生成决策；
 * - **抗歧义**：身份段采用「类型标签 + 长度前缀」序列化，`["ab","c"]` 与 `["a","bc"]` 不会撞键
 *   （`hashSeed` 直接拼接的 F-08 教训）；双 32 位 lane 降低大规模资产（每栋楼千级零件）的撞键概率。
 *
 * 运行时唯一消费链：`deriveAppearance` 的结果经 `encodeSVariant` 写成顶点属性 `_SVAR`，
 * 着色层 `SceneFrameworkThree/src/adapter/appearanceShader.ts` 消费；GPU 侧浮点哈希只做连续
 * 噪声（macro / 混合权重），不参与逐件身份判定（跨驱动不保证逐位一致）。
 */

export const APPEARANCE_PROFILE = "appearance-v1" as const;

export type AppearanceSegment = string | number;
export type AppearanceSeed = readonly [number, number];

export interface AppearanceOptions {
  /** 变体集层数（1..4）；缺省 1。非整数或越界显式抛错，不静默夹逼。 */
  readonly variants?: number;
}

export interface AppearanceSample {
  /** 相位偏移（tile 单位，[0,1)）。 */
  readonly phaseU: number;
  readonly phaseV: number;
  /** 逐件 U 翻转（法线贴图 x 随翻转取反，见 appearanceShader）。 */
  readonly flipU: boolean;
  /** 逐件 90° 旋转（0..3；P1 默认不启用，留给后续法线/切向联动）。 */
  readonly rot90: 0 | 1 | 2 | 3;
  /** 变体集层号（0..variants-1）。 */
  readonly variant: number;
  /** 明度 / 粗糙度微扰随机数（[0,1)，0.5 为中值）。 */
  readonly tone: number;
  readonly rough: number;
}

function fmix32(value: number): number {
  let h = value >>> 0;
  h ^= h >>> 16;
  h = Math.imul(h, 0x85ebca6b) >>> 0;
  h ^= h >>> 13;
  h = Math.imul(h, 0xc2b2ae35) >>> 0;
  h ^= h >>> 16;
  return h >>> 0;
}

function mixWord(hash: number, word: number, mult: number, rot: number): number {
  const mixed = Math.imul(hash ^ (word >>> 0), mult) >>> 0;
  return (((mixed << rot) | (mixed >>> (32 - rot))) ^ (hash >>> 11)) >>> 0;
}

/** 段文本编码：类型标签 + 长度 + UTF-16 码元（长度前缀消除拼接歧义）。 */
function segmentWords(segment: AppearanceSegment): number[] {
  let tag: number;
  let text: string;
  if (typeof segment === "number") {
    if (!Number.isFinite(segment)) {
      throw new RangeError(`appearanceHash: 身份段包含非有限数字 ${String(segment)}`);
    }
    tag = 0x11;
    // -0 与 0 归一到同一文本，避免同一身份因符号零产生两个值。
    text = String(Object.is(segment, -0) ? 0 : segment);
  } else if (typeof segment === "string") {
    tag = 0x12;
    text = segment;
  } else {
    throw new TypeError(`appearanceHash: 身份段只接受 string | number，收到 ${typeof segment}`);
  }
  const words = [0x10000 | tag, text.length >>> 0];
  for (let i = 0; i < text.length; i++) words.push(text.charCodeAt(i) >>> 0);
  words.push(0x7fffffff);
  return words;
}

/**
 * 结构化身份哈希：长度前缀序列化 + 双 32 位 lane 整数混合。
 * 返回 `[laneA, laneB]`，可直接映射到 [0,1) 单位量或继续派生。
 */
export function appearanceHash(identity: readonly AppearanceSegment[]): AppearanceSeed {
  if (!Array.isArray(identity)) {
    throw new TypeError("appearanceHash: identity 必须是段数组");
  }
  let a = 0x811c9dc5;
  let b = 0x9e3779b9;
  for (const segment of identity) {
    for (const word of segmentWords(segment)) {
      a = mixWord(a, word, 0x01000193, 5);
      b = mixWord(b, word ^ 0x5bd1e995, 0x85ebca6b, 7);
    }
  }
  return [fmix32(a), fmix32(b ^ 0xa5a5a5a5)] as const;
}

function unit(lane: number): number {
  return (lane >>> 0) / 4294967296;
}

/**
 * 由稳定身份派生一组外观随机量。同身份 + 同 variants 永远逐位一致。
 * 各 lane 互相独立加盐，避免不同通道之间相关（相位与色调不能同步）。
 */
export function deriveAppearance(
  identity: readonly AppearanceSegment[],
  options: AppearanceOptions = {},
): AppearanceSample {
  const variants = options.variants ?? 1;
  if (!Number.isInteger(variants) || variants < 1 || variants > 4) {
    throw new RangeError(`deriveAppearance: variants 必须为 1..4 的整数，收到 ${String(variants)}`);
  }
  const [a, b] = appearanceHash(identity);
  const c = fmix32((a ^ 0x9e3779b9) + Math.imul(b, 0x85ebca6b));
  const d = fmix32((b ^ 0xc2b2ae35) + Math.imul(a, 0x27d4eb2f));
  const variant = (c >>> 1) % variants;
  const rot90 = (((c >>> 9) & 0x3) as 0 | 1 | 2 | 3);
  return {
    phaseU: unit(a),
    phaseV: unit(b),
    flipU: (c & 1) === 1,
    rot90,
    variant,
    tone: unit(c ^ 0x5bd1e995),
    rough: unit(d),
  };
}

/** 变体集烘焙种子：与主 seed 正交、稳定（供 P3 变体集烘焙按层派生）。 */
export function variantSeed(baseSeed: number, variantIndex: number): number {
  if (!Number.isInteger(variantIndex) || variantIndex < 0) {
    throw new RangeError(`variantSeed: variantIndex 必须为非负整数，收到 ${String(variantIndex)}`);
  }
  const base = (Number.isFinite(baseSeed) ? baseSeed : 0) >>> 0;
  return fmix32((base + Math.imul(variantIndex + 1, 0x9e3779b1)) >>> 0);
}

/**
 * 把外观采样编码成顶点属性 `_SVAR = (phaseU, phaseV, variantCode, tone)`。
 * `variantCode = variant + (flipU ? 0.5 : 0)`：整数部分为变体层号，小数部分 0.5 表示 U 翻转；
 * 与着色层 `apVariantIndex / apFlipU` 解码口径一一对应（单测锁定）。
 */
export function encodeSVariant(sample: AppearanceSample): readonly [number, number, number, number] {
  return [
    sample.phaseU,
    sample.phaseV,
    sample.variant + (sample.flipU ? 0.5 : 0),
    sample.tone,
  ] as const;
}

/** 解码 `_SVAR.z`（与 GLSL `floor(z + 0.001)` / `fract(z) > 0.25` 同口径）。 */
export function decodeSVariantCode(code: number): { variant: number; flipU: boolean } {
  const safe = Number.isFinite(code) ? Math.max(0, code) : 0;
  const variant = Math.floor(safe + 0.001);
  const frac = safe - Math.floor(safe + 0.001);
  return { variant, flipU: frac > 0.25 };
}
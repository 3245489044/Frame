/**
 * 作曲语法：从「原型 + 种子」生成一首可烘焙的曲目。
 *
 * 这不是随机音符发生器。四个约束保证它"像音乐"：
 * 1. 旋律只用调式音级（degree），永远不出现音外音；
 * 2. 和声由"每小节一个级数"的进行给出，pattern 只写**相对材料**，
 *    小节的和声靠 `transpose` 叠加——所以一份 pattern 能跟着进行走；
 * 3. 节奏按原型分档：铺底走长音、律动走固定网格、旋律留白；
 * 4. 所有随机走命名流，同一 brief 永远得到同一首。
 *
 * 原型决定"听起来像什么场景"，brief 决定"这一首的参数"。
 */

import { createChannelRng, type Rng } from "./rng.js";
import { scaleSteps } from "./scale.js";
import type {
  MusicTrack,
  NoteEvent,
  Pattern,
  ScaleName,
  StemPatternRef,
  StemSpec,
} from "./types.js";

export const ARCHETYPES = ["menu", "stealth", "combat", "extraction", "ambient"] as const;
export type Archetype = (typeof ARCHETYPES)[number];

/** 音色槽位：与 voices.json 的 id 对齐，可用 palette 覆盖成别的音色。 */
export type VoiceSlot = "bass" | "pad" | "pluck" | "bell" | "kick" | "hat";

interface StemRecipe {
  id: string;
  gain: number;
  slots: readonly VoiceSlot[];
}

interface ArchetypeSpec {
  bpm: readonly [number, number];
  scales: readonly ScaleName[];
  /**
   * 和声进行按"音阶长度"分开写：五声调式只有 5 个音级，套七声的
   * i–VI–III–VII 会跨八度乱走。每小节一个级数，循环使用。
   */
  progressions: {
    penta: readonly (readonly number[])[];
    hepta: readonly (readonly number[])[];
  };
  reverb: { seconds: number; decay: number; wet: number };
  /** 主音色（高频架式衰减）；只有需要"久听不刺"的原型才给。 */
  tone?: { shelfDb: number; shelfHz: number };
  /**
   * 立体声加宽。鼓驱动的曲子（combat/extraction）能量都在居中的底鼓与贝斯上，
   * 实测宽度只有 0.13–0.15，听起来就是"单声道"——把 side 推高一点，
   * 但分频点抬到 200Hz 让低频仍然咬合在中间。
   */
  width?: { sideGainDb: number; sideHighpass: number };
  stems: readonly StemRecipe[];
  density: number;
}

const SPEC: Record<Archetype, ArchetypeSpec> = {
  menu: {
    bpm: [72, 90],
    scales: ["minorPentatonic", "dorian"],
    progressions: {
      penta: [[0, 0, 3, 2], [0, 2, 3, 2]],
      hepta: [[0, 5, 2, 6], [0, 3, 4, 0]],
    },
    reverb: { seconds: 2.2, decay: 2, wet: 0.18 },
    // menu 是"长时间悬在后台"的音乐：3kHz 以上压 2.5dB，久听不刺。
    tone: { shelfDb: -2.5, shelfHz: 3000 },
    stems: [
      { id: "bed", gain: 0.5, slots: ["bass"] },
      { id: "pad", gain: 0.8, slots: ["pad"] },
    ],
    density: 0.35,
  },
  stealth: {
    bpm: [88, 104],
    scales: ["phrygian", "minor"],
    progressions: {
      // phrygian 的 bII 是"威胁感"的来源，但只在第二小节出现，别一直杵着
      penta: [[0, 0, 3, 0], [0, 3, 2, 0]],
      hepta: [[0, 1, 0, 4], [0, 0, 1, 0]],
    },
    reverb: { seconds: 2, decay: 2.6, wet: 0.3 },
    stems: [
      { id: "bed", gain: 0.55, slots: ["bass"] },
      { id: "pad", gain: 0.7, slots: ["pad"] },
      { id: "rhythm", gain: 0.65, slots: ["kick", "hat"] },
    ],
    density: 0.3,
  },
  combat: {
    bpm: [118, 140],
    scales: ["minorPentatonic", "minor"],
    progressions: {
      penta: [[0, 0, 3, 2], [0, 3, 2, 3]],
      hepta: [[0, 5, 2, 6], [0, 3, 4, 2]],
    },
    reverb: { seconds: 1.6, decay: 2.4, wet: 0.22 },
    width: { sideGainDb: 4.5, sideHighpass: 220 },
    stems: [
      { id: "bed", gain: 0.55, slots: ["bass"] },
      // combat 之前只有"贝斯 + 鼓 + 拨弦"，中频是空的：既没有和声把耳朵"垫住"，
      // 也没有任何宽的东西（底鼓和贝斯都在正中），所以实测宽度只有 0.14。
      { id: "pad", gain: 0.62, slots: ["pad"] },
      { id: "rhythm", gain: 1, slots: ["kick", "hat"] },
      { id: "push", gain: 0.9, slots: ["pluck"] },
    ],
    density: 0.75,
  },
  extraction: {
    bpm: [100, 116],
    scales: ["dorian", "major"],
    progressions: {
      penta: [[0, 3, 2, 3], [0, 2, 3, 4]],
      hepta: [[0, 5, 3, 4], [0, 3, 2, 4]],
    },
    reverb: { seconds: 2.2, decay: 2.2, wet: 0.24 },
    width: { sideGainDb: 4.5, sideHighpass: 220 },
    stems: [
      { id: "bed", gain: 0.5, slots: ["bass"] },
      { id: "pad", gain: 0.6, slots: ["pad"] },
      { id: "rhythm", gain: 0.8, slots: ["kick", "hat"] },
      { id: "melody", gain: 0.85, slots: ["pluck"] },
    ],
    density: 0.55,
  },
  ambient: {
    bpm: [58, 72],
    scales: ["major", "dorian"],
    progressions: {
      penta: [[0, 0, 3, 2], [0, 2, 0, 3]],
      hepta: [[0, 5, 3, 0], [0, 3, 0, 5]],
    },
    reverb: { seconds: 3.2, decay: 1.8, wet: 0.36 },
    stems: [
      { id: "pad", gain: 0.8, slots: ["pad"] },
      { id: "melody", gain: 0.88, slots: ["bell"] },
    ],
    density: 0.2,
  },
};

export interface ComposeBrief {
  id: string;
  archetype: Archetype;
  /** 缺省取原型区间内的随机值。 */
  bpm?: number;
  /** 缺省 4；内部会取偶数（pad/旋律按 2 小节乐句）。 */
  bars?: number;
  beatsPerBar?: number;
  root?: number;
  scale?: ScaleName;
  /** 0..1，控制音符密度与出现概率。 */
  density?: number;
  seed?: string;
  palette?: Partial<Record<VoiceSlot, string>>;
}

export interface ComposeResult {
  track: MusicTrack;
  patterns: Pattern[];
}

const DIVISION = 16;

/**
 * 段落：一首曲子不能从头到尾同一套乐器全开。
 * intro（前奏，只有 bed+pad）→ build（只有镲片，鼓在攒力）→ main（全开）
 * → break（抽掉鼓，只留和声铺底，制造落差）→ fill（十六分滚奏回去）。
 * 没有段落，8 小节和 4 小节的听感就是"同一段无限重复"。
 */
interface Arrangement {
  /** 前奏结束小节（不含）。 */
  intro: number;
  /** build 小节（只有镲片）；-1 = 无。 */
  build: number;
  /** 主体开始小节。 */
  main: number;
  /** 抽掉鼓的小节；-1 = 无。 */
  breakBar: number;
  /** 加花小节；-1 = 无。 */
  fillBar: number;
}

function arrangeFor(bars: number): Arrangement {
  if (bars >= 8) return { intro: 2, build: 2, main: 3, breakBar: 6, fillBar: 7 };
  if (bars >= 4) return { intro: 1, build: -1, main: 1, breakBar: -1, fillBar: 3 };
  return { intro: 0, build: -1, main: 0, breakBar: -1, fillBar: -1 };
}

export function composeTrack(brief: ComposeBrief): ComposeResult {
  const spec = SPEC[brief.archetype];
  const seed = brief.seed ?? brief.id;
  const rng = createChannelRng(seed, "compose");

  const bars = evenAtLeast2(brief.bars ?? 4);
  const beatsPerBar = Math.max(2, Math.round(brief.beatsPerBar ?? 4));
  const bpm = Math.round(
    brief.bpm ?? spec.bpm[0] + rng.next() * (spec.bpm[1] - spec.bpm[0]),
  );
  const root = Math.round(brief.root ?? 45);
  const scale = brief.scale ?? pick(rng, spec.scales);
  const density = clamp01(brief.density ?? spec.density);
  const progressionSet = scaleSteps(scale).length === 5 ? spec.progressions.penta : spec.progressions.hepta;
  const progression = pick(rng, progressionSet);
  const chordAt = (bar: number): number => progression[bar % progression.length] ?? 0;
  const voice = (slot: VoiceSlot): string => brief.palette?.[slot] ?? slot;
  const plan = arrangeFor(bars);

  const patterns: Pattern[] = [];
  const stems: StemSpec[] = [];

  for (const recipe of spec.stems) {
    const stemRng = createChannelRng(seed, `stem:${recipe.id}`);
    switch (recipe.id) {
      case "bed":
        stems.push(buildBed(brief, recipe, stemRng, bars, density, chordAt, voice, patterns, plan));
        break;
      case "pad":
        stems.push(buildPad(brief, recipe, stemRng, bars, chordAt, voice, patterns, plan));
        break;
      case "rhythm":
        stems.push(buildRhythm(brief, recipe, stemRng, bars, density, voice, patterns, plan));
        break;
      default:
        stems.push(buildMelody(brief, recipe, stemRng, bars, chordAt, density, voice, patterns, plan));
        break;
    }
  }

  const reverb = spec.reverb;
  const track: MusicTrack = {
    schema: "music-track/v1",
    id: brief.id,
    bpm,
    bars,
    beatsPerBar,
    key: { root, scale },
    reverb: { ...reverb },
    normalize: { mode: "peak", targetDb: -1 },
    ...(spec.tone ? { tone: { ...spec.tone } } : {}),
    ...(spec.width ? { width: { ...spec.width } } : {}),
    stems,
  };

  return { track, patterns };
}

export function archetypeDefaults(archetype: Archetype): {
  bpm: readonly [number, number];
  scales: readonly ScaleName[];
  stems: readonly string[];
  density: number;
} {
  const spec = SPEC[archetype];
  return { bpm: spec.bpm, scales: spec.scales, stems: spec.stems.map((stem) => stem.id), density: spec.density };
}

// ---------------------------------------------------------------------------
// 节奏与动机素材
//
// 这些都是"音乐常识"而不是随机数：鼓组有固定的常用型，旋律有固定的动机形状。
// 从素材里挑一个，比每个位置掷骰子更像人写的——骰子出来的节奏落在十六分
// 的缝里，听感是"不会弹"，而不是"有个性"。
// ---------------------------------------------------------------------------

interface NoteCell {
  step: number;
  degree: number;
  len?: number;
}

interface HitCell {
  step: number;
  vel: number;
}

/** 正拍重、反拍轻：所有音符一个力度的话，鼓组听起来像打字机。 */
function accentOf(step: number): number {
  if (step === 0) return 0.95;
  if (step === 8) return 0.86;
  if (step === 4 || step === 12) return 0.78;
  return 0.68;
}

/** 贝斯律动按密度分三档：长音、切分、十六分驱动。 */
function bassFigures(density: number): readonly (readonly NoteCell[])[] {
  if (density < 0.35) {
    return [
      [{ step: 0, degree: 0, len: 8 }, { step: 8, degree: 0, len: 4 }, { step: 12, degree: 3, len: 2 }],
      [{ step: 0, degree: 0, len: 10 }, { step: 10, degree: 0, len: 4 }],
    ];
  }
  if (density < 0.7) {
    return [
      [{ step: 0, degree: 0, len: 4 }, { step: 6, degree: 0, len: 2 }, { step: 8, degree: 0, len: 4 }, { step: 14, degree: 3, len: 2 }],
      [{ step: 0, degree: 0, len: 6 }, { step: 8, degree: 3, len: 2 }, { step: 10, degree: 0, len: 6 }],
    ];
  }
  return [
    [{ step: 0, degree: 0, len: 3 }, { step: 4, degree: 0, len: 2 }, { step: 6, degree: 3, len: 2 }, { step: 8, degree: 0, len: 3 }, { step: 12, degree: 3, len: 2 }, { step: 14, degree: 0, len: 2 }],
    [{ step: 0, degree: 0, len: 3 }, { step: 3, degree: 0, len: 2 }, { step: 6, degree: 3, len: 2 }, { step: 8, degree: 0, len: 3 }, { step: 11, degree: 0, len: 2 }, { step: 14, degree: 3, len: 2 }],
  ];
}

const KICK_SPARSE: readonly HitCell[] = [
  { step: 0, vel: 1 },
  { step: 8, vel: 0.88 },
];

const KICK_BACKBEAT: readonly HitCell[] = [
  { step: 0, vel: 1 },
  { step: 4, vel: 0.76 },
  { step: 8, vel: 0.94 },
  { step: 12, vel: 0.78 },
];

const KICK_BROKEN: readonly HitCell[] = [
  { step: 0, vel: 1 },
  { step: 6, vel: 0.64 },
  { step: 8, vel: 0.9 },
  { step: 14, vel: 0.58 },
];

const HAT_OFFBEAT: readonly HitCell[] = [
  { step: 2, vel: 0.4 },
  { step: 6, vel: 0.32 },
  { step: 10, vel: 0.42 },
  { step: 14, vel: 0.34 },
];

const HAT_EIGHTHS: readonly HitCell[] = [
  { step: 0, vel: 0.46 },
  { step: 2, vel: 0.28 },
  { step: 4, vel: 0.5 },
  { step: 6, vel: 0.28 },
  { step: 8, vel: 0.44 },
  { step: 10, vel: 0.28 },
  { step: 12, vel: 0.5 },
  { step: 14, vel: 0.28 },
];

const HAT_SIXTEENTH_GHOSTS: readonly HitCell[] = [
  { step: 0, vel: 0.44 },
  { step: 2, vel: 0.26 },
  { step: 3, vel: 0.16 },
  { step: 4, vel: 0.48 },
  { step: 6, vel: 0.26 },
  { step: 7, vel: 0.16 },
  { step: 8, vel: 0.42 },
  { step: 10, vel: 0.26 },
  { step: 11, vel: 0.16 },
  { step: 12, vel: 0.48 },
  { step: 14, vel: 0.26 },
  { step: 15, vel: 0.16 },
];

/**
 * 旋律动机：一小节的音型，全部落在八分/四分网格上。
 * 音符数压在 3–4 个，留白比塞满更"像旋律"；第 4 条是下行收尾型。
 */
const MELODY_MOTIFS: readonly (readonly NoteCell[])[] = [
  [{ step: 0, degree: 0, len: 4 }, { step: 4, degree: 2, len: 2 }, { step: 6, degree: 1, len: 2 }, { step: 10, degree: 2, len: 4 }],
  [{ step: 2, degree: 2, len: 2 }, { step: 4, degree: 3, len: 2 }, { step: 8, degree: 0, len: 6 }, { step: 14, degree: 2, len: 2 }],
  [{ step: 0, degree: 3, len: 4 }, { step: 6, degree: 2, len: 2 }, { step: 8, degree: 0, len: 6 }],
  [{ step: 0, degree: 4, len: 2 }, { step: 2, degree: 3, len: 2 }, { step: 4, degree: 2, len: 2 }, { step: 8, degree: 0, len: 6 }],
];

// ---------------------------------------------------------------------------
// 各层生成
// ---------------------------------------------------------------------------

function buildBed(
  brief: ComposeBrief,
  recipe: StemRecipe,
  rng: Rng,
  bars: number,
  density: number,
  chordAt: (bar: number) => number,
  voice: (slot: VoiceSlot) => string,
  patterns: Pattern[],
  plan: Arrangement,
): StemSpec {
  const figure = pick(rng, bassFigures(density));
  const steps: NoteEvent[] = figure.map((cell) => ({
    step: cell.step,
    degree: cell.degree,
    len: cell.len,
    vel: round2(accentOf(cell.step) + rng.next() * 0.04),
  }));
  const pattern: Pattern = {
    id: `${brief.id}:bed`,
    division: DIVISION,
    bars: 1,
    voice: voice(recipe.slots[0] ?? "bass"),
    steps,
  };
  patterns.push(pattern);
  return {
    id: recipe.id,
    gain: recipe.gain,
    patterns: eachBar(bars, (bar) => ({
      pattern: pattern.id,
      from: bar,
      to: bar + 1,
      transpose: chordAt(bar),
      // 前奏收一点、break 段再收一点：段落之间的"进出"靠增益，不靠换素材
      gain: bar < plan.intro ? 0.82 : bar === plan.breakBar ? 0.9 : bar === plan.fillBar ? 0.9 : 1,
    })),
  };
}

function buildPad(
  brief: ComposeBrief,
  recipe: StemRecipe,
  rng: Rng,
  bars: number,
  chordAt: (bar: number) => number,
  voice: (slot: VoiceSlot) => string,
  patterns: Pattern[],
  plan: Arrangement,
): StemSpec {
  // 一小节一个和弦：铺底必须跟着每小节换，否则 pad 还停在主和弦、贝斯已经走了，
  // 直接变成不协和（之前 pad 是 2 小节、贝斯 1 小节，第 2 小节就在打架）。
  // 抬一个八度：主音在 E1–E2（41–82Hz），pad 不抬就是和贝斯抢同一片低频。
  const steps: NoteEvent[] = [{ step: 0, degree: 0, octave: 1, len: 14, vel: 0.62 }];
  if (rng.next() < 0.6) steps.push({ step: 0, degree: 2, octave: 1, len: 12, vel: 0.4 });
  if (rng.next() < 0.35) steps.push({ step: 0, degree: 4, octave: 1, len: 10, vel: 0.28 });
  const pattern: Pattern = {
    id: `${brief.id}:pad`,
    division: DIVISION,
    bars: 1,
    voice: voice(recipe.slots[0] ?? "pad"),
    steps,
  };
  patterns.push(pattern);

  // 加花小节的铺底加一个八度上的高声部：整首曲子的最高点放在这里，
  // 循环回前奏时才有"落下来"的落差。
  let fillId: string | null = null;
  if (plan.fillBar >= 0) {
    const lift: Pattern = {
      id: `${brief.id}:pad-lift`,
      division: DIVISION,
      bars: 1,
      voice: voice(recipe.slots[0] ?? "pad"),
      steps: [
        { step: 0, degree: 0, octave: 2, len: 12, vel: 0.34 },
        { step: 0, degree: 2, octave: 2, len: 8, vel: 0.24 },
      ],
    };
    patterns.push(lift);
    fillId = lift.id;
  }

  return {
    id: recipe.id,
    gain: recipe.gain,
    patterns: eachBar(bars, (bar) => {
      const refs: StemPatternRef[] = [
        {
          pattern: pattern.id,
          from: bar,
          to: bar + 1,
          transpose: chordAt(bar),
          gain: bar < plan.intro ? 0.86 : bar === plan.breakBar ? 1.08 : 1,
        },
      ];
      if (fillId && bar === plan.fillBar) {
        refs.push({ pattern: fillId, from: bar, to: bar + 1, transpose: chordAt(bar) });
      }
      return refs;
    }).flat(),
  };
}

function buildRhythm(
  brief: ComposeBrief,
  recipe: StemRecipe,
  rng: Rng,
  bars: number,
  density: number,
  voice: (slot: VoiceSlot) => string,
  patterns: Pattern[],
  plan: Arrangement,
): StemSpec {
  // 鼓和镲都从**固定节奏型**里挑，而不是随机抽时刻：
  // 之前镲片是"每个八分音符都掷一次骰子"，出来的是 2,6,8,10,12,14 这种残疾节奏，
  // 听起来像有人在乱敲铁片，而不是律动。
  const kickFigure = density < 0.35 ? KICK_SPARSE : density < 0.75 ? KICK_BACKBEAT : pick(rng, [KICK_BACKBEAT, KICK_BROKEN]);
  const kickSteps: NoteEvent[] = kickFigure.map((cell) => ({ step: cell.step, vel: cell.vel }));
  const kick: Pattern = {
    id: `${brief.id}:kick`,
    division: DIVISION,
    bars: 1,
    voice: voice(recipe.slots[0] ?? "kick"),
    steps: kickSteps,
  };

  const hatFigure = density < 0.4 ? HAT_OFFBEAT : density < 0.75 ? HAT_EIGHTHS : HAT_SIXTEENTH_GHOSTS;
  const hatSteps: NoteEvent[] = hatFigure.map((cell) => ({
    step: cell.step,
    vel: round2(Math.max(0.1, cell.vel + rng.next() * 0.03)),
  }));
  const hat: Pattern = {
    id: `${brief.id}:hat`,
    division: DIVISION,
    bars: 1,
    voice: voice(recipe.slots[1] ?? "hat"),
    steps: hatSteps,
  };
  patterns.push(kick, hat);

  // 加花：最后一个八分滚成十六分，力度线性抬到 0.62，末尾一脚踩空（14 位留白）。
  let fill: Pattern | null = null;
  if (plan.fillBar >= 0) {
    const roll: NoteEvent[] = [];
    for (let step = 0; step < DIVISION; step++) {
      if (step >= 14) continue;
      roll.push({ step, vel: round2(0.28 + (step / 16) * 0.34 + (step % 4 === 0 ? 0.08 : 0)) });
    }
    fill = {
      id: `${brief.id}:fill`,
      division: DIVISION,
      bars: 1,
      voice: voice(recipe.slots[1] ?? "hat"),
      steps: roll,
    };
    patterns.push(fill);
  }

  const refs: StemPatternRef[] = [];
  for (let bar = plan.intro; bar < bars; bar++) {
    if (bar === plan.breakBar) continue; // break：鼓全撤，只留和声与旋律
    const isFill = fill !== null && bar === plan.fillBar;
    const isBuild = bar === plan.build;
    // build 段：鼓只给 0.55（能听见、但明显没到顶），镲片照常——攒力靠"下一小节砸满"，
    // 不靠"前面什么都不放"（整小节真空会听成卡带）。
    refs.push({
      pattern: kick.id,
      from: bar,
      to: bar + 1,
      gain: isBuild ? 0.55 : bar === plan.main ? 0.9 : 1,
    });
    refs.push({
      pattern: isFill && fill !== null ? fill.id : hat.id,
      from: bar,
      to: bar + 1,
      gain: isBuild ? 0.85 : 1,
    });
  }
  return { id: recipe.id, gain: recipe.gain, patterns: refs };
}

function buildMelody(
  brief: ComposeBrief,
  recipe: StemRecipe,
  rng: Rng,
  bars: number,
  chordAt: (bar: number) => number,
  density: number,
  voice: (slot: VoiceSlot) => string,
  patterns: Pattern[],
  plan: Arrangement,
): StemSpec {
  // 旋律必须离开贝斯音域：拨弦抬两个八度（E3–E5），钟琴抬三个八度（E4–E6），
  // 否则"旋律层"和铺底挤在同一片低频，混起来只剩一团嗡嗡。
  const octave = recipe.slots[0] === "bell" ? 3 : 2;

  // 主题是**一小节的动机 + 一小节的变奏**，动机落在八分/四分网格上。
  // 之前的写法是"每隔三步加一个随机偏移"，等于把音符全塞在十六分的缝里
  // （实测 s9/s15/s18/s20），没有一个音踩拍，听着就是"不会弹"。
  const motif = pick(rng, MELODY_MOTIFS);
  const steps: NoteEvent[] = [];
  const head = density < 0.4 ? motif.slice(0, Math.max(2, motif.length - 1)) : motif;
  for (const cell of head) {
    steps.push({ step: cell.step, degree: cell.degree, octave, len: cell.len ?? 2, vel: round2(0.5 + rng.next() * 0.16) });
  }

  // 变奏：节奏照搬，末音抬高一级并把长音拉开，制造"一个乐句说完"的收束感。
  const tail = pick(rng, [-1, 0, 1]);
  for (const cell of head.slice(0, -1)) {
    steps.push({ step: DIVISION + cell.step, degree: cell.degree, octave, len: cell.len ?? 2, vel: round2(0.46 + rng.next() * 0.14) });
  }
  const lastCell = head[head.length - 1]!;
  steps.push({
    step: DIVISION + lastCell.step,
    degree: Math.max(0, Math.min(7, lastCell.degree + tail)),
    octave,
    len: 6,
    vel: 0.56,
  });

  const pattern: Pattern = {
    id: `${brief.id}:${recipe.id}`,
    division: DIVISION,
    bars: 2,
    voice: voice(recipe.slots[0] ?? "pluck"),
    // 乐句内的力度弧线：一小节比一小节更"往前推"（0.92 → 1.04），
    // 收束音再压回来。平直力度的旋律，哪怕音高对，也像在念稿子。
    steps: steps.map((cell) => ({
      ...cell,
      vel: round2(Math.max(0.2, Math.min(1, cell.vel! * (0.92 + 0.12 * (cell.step / (DIVISION * 2))) * (cell.len === 6 ? 0.94 : 1)))),
    })),
  };
  patterns.push(pattern);

  // 乐句进入点跟着段落走：前奏只有 bed + pad，旋律从主体（main）第一小节进来。
  const enter = Math.max(plan.main, 0);
  const refs: StemPatternRef[] = [];
  for (let bar = enter; bar + 2 <= bars; bar += 2) {
    refs.push({
      pattern: pattern.id,
      from: bar,
      to: bar + 2,
      transpose: chordAt(bar),
      gain: bar + 2 > bars - 1 ? 0.85 : 1,
    });
  }
  if (refs.length === 0) {
    refs.push({ pattern: pattern.id, from: 0, to: Math.min(2, bars), transpose: chordAt(0) });
  }
  return { id: recipe.id, gain: recipe.gain, patterns: refs };
}

// ---------------------------------------------------------------------------

function eachBar<T>(bars: number, make: (bar: number) => T): T[] {
  return Array.from({ length: bars }, (_, bar) => make(bar));
}

function evenAtLeast2(value: number): number {
  const rounded = Math.max(2, Math.round(value));
  return rounded % 2 === 0 ? rounded : rounded + 1;
}

function clamp01(value: number): number {
  return Math.max(0, Math.min(1, value));
}

function round2(value: number): number {
  return Math.round(value * 100) / 100;
}

function pick<T>(rng: Rng, items: readonly T[]): T {
  return items[Math.min(items.length - 1, rng.int(items.length))]!;
}

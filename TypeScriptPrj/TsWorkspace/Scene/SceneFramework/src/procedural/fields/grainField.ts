/**
 * 方向性木纹场（唯一实现）：`wood` / `weathered_wood` / `wood_boards` / `genericWood`
 * 以及通用材质 `woodField` 算子全部消费这一份，不再各自拷贝「环带 + 噪声」。
 *
 * 坐标约定（与 `projection.mode="grain"` 的投影坐标一一对应）：
 * - `u` 沿纹轴（顺纹），`v` 垂直纹轴（横纹），单位 = 一个 tile；
 * - 相位只沿横纹推进 `v * rings`，扰动 `meander` 只沿顺纹低频漂移（≤1.5 cycle），
 *   所以纹线永远顺着纹轴走，不会像 2D fbm 等值线那样闭合成大理石漩涡；
 * - 纤维用「沿纹低频 × 横纹高频」的各向异性值噪声（拉伸比 40–100:1），
 *   且直接按「每 tile 周期数」传 cells —— 不再预乘坐标，杜绝 672 格超采样混叠；
 * - 早/晚材 albedo 明暗比 ≤ 1.35:1（`contrast`），辨识度主要交给粗糙度与微法线。
 *
 * 纯函数、不依赖 THREE/DOM；同参数同坐标逐位一致。
 */

import { clamp01, hash31, mixN, smooth01 } from "../noise.js";
import { readColor, readNum, type Params, type Rgb } from "../params.js";
import type { SurfaceSample } from "../surface.js";
import type { SurfaceFn } from "../presets/types.js";

/** 树种剖面（纯数据）：算法只有一份，树种只是换参数。 */
export interface WoodSpecies {
  readonly key: string;
  /** 早材固有色（线性空间）。 */
  readonly baseColor: Rgb;
  /** 早/晚材 albedo 差幅（0..0.35）。 */
  readonly contrast: number;
  /** 每张图（横纹 tile）生长线周期数。 */
  readonly rings: number;
  /** 生长线相位扰动幅度（cycle，≤1.5）。 */
  readonly meander: number;
  /** 粗糙度区间 [低, 高]。 */
  readonly roughRange: readonly [number, number];
  /** 风化灰化强度（0..1）。 */
  readonly grey: number;
  /** 灰化目标色（线性空间）。 */
  readonly greyColor: Rgb;
  /** 节疤密度（0..1，0 = 无）。 */
  readonly knot: number;
  /** 高度起伏幅度（0..1）。 */
  readonly bump: number;
  readonly seed: number;
  /** 拼板时板间色差幅度（0..1）。 */
  readonly boardTone: number;
}

export const WOOD_SPECIES: Readonly<Record<string, WoodSpecies>> = Object.freeze({
  /** 桧 / 直纹原木：浅暖色、细密直纹。 */
  hinoki: {
    key: "hinoki",
    baseColor: [0.3, 0.205, 0.12],
    contrast: 0.12,
    rings: 40,
    meander: 0.9,
    roughRange: [0.58, 0.74],
    grey: 0.12,
    greyColor: [0.23, 0.2, 0.165],
    knot: 0.15,
    bump: 0.26,
    seed: 43,
    boardTone: 0.05,
  },
  /** 风化杉：灰褐、纹距略宽、灰化重。 */
  cedar_weathered: {
    key: "cedar_weathered",
    baseColor: [0.15, 0.112, 0.08],
    contrast: 0.16,
    rings: 48,
    meander: 1.3,
    roughRange: [0.76, 0.9],
    grey: 0.55,
    greyColor: [0.108, 0.104, 0.098],
    knot: 0.12,
    bump: 0.3,
    seed: 53,
    boardTone: 0.06,
  },
  /** 橡木拼板：偏深、晚材带明显、板间色差大。 */
  oak: {
    key: "oak",
    baseColor: [0.185, 0.125, 0.085],
    contrast: 0.17,
    rings: 44,
    meander: 1.0,
    roughRange: [0.7, 0.88],
    grey: 0.3,
    greyColor: [0.125, 0.115, 0.1],
    knot: 0.15,
    bump: 0.34,
    seed: 11,
    boardTone: 0.05,
  },
});

export const WOOD_SPECIES_NAMES: readonly string[] = Object.freeze(Object.keys(WOOD_SPECIES));

export function woodSpeciesOf(name: string): WoodSpecies {
  const species = WOOD_SPECIES[name];
  if (!species) throw new Error(`未知木种: ${name}（可用: ${WOOD_SPECIES_NAMES.join(" / ")}）`);
  return species;
}

/* ───────────────────────── 平铺各向异性噪声 ───────────────────────── */

function frac(x: number): number {
  return x - Math.floor(x);
}

function smooth(t: number): number {
  return t * t * (3 - 2 * t);
}

/** 平铺值噪声：x/y 各自按整数周期 px/py 环绕（两轴周期相互独立）。 */
function periodicNoise(x: number, y: number, px: number, py: number, seed: number): number {
  const xi = Math.floor(x);
  const yi = Math.floor(y);
  const xf = x - xi;
  const yf = y - yi;
  const u = smooth(xf);
  const v = smooth(yf);
  const wrap = (n: number, p: number): number => (p > 0 ? ((n % p) + p) % p : n);
  const x0 = wrap(xi, px);
  const x1 = wrap(xi + 1, px);
  const y0 = wrap(yi, py);
  const y1 = wrap(yi + 1, py);
  const a = hash31(x0, y0, 0, seed);
  const b = hash31(x1, y0, 0, seed);
  const c = hash31(x0, y1, 0, seed);
  const d = hash31(x1, y1, 0, seed);
  return a + (b - a) * u + (c - a) * v + (a - b - c + d) * u * v;
}

/**
 * 各向异性平铺 fbm：`cellsU` × `cellsV` 为每 tile 的整数周期数（两轴独立环绕）。
 * 想得到「顺纹长纤维」就传 `cellsU << cellsV`（如 2 × 96 → 48:1 拉伸）。
 */
export function anisoFbm(
  u: number,
  v: number,
  cellsU: number,
  cellsV: number,
  octaves: number,
  seed: number,
): number {
  let amp = 0.5;
  let sum = 0;
  let norm = 0;
  const fu = Math.max(1, Math.round(cellsU));
  const fv = Math.max(1, Math.round(cellsV));
  for (let i = 0; i < octaves; i++) {
    const m = 1 << i;
    sum += amp * periodicNoise(u * fu * m, v * fv * m, fu * m, fv * m, seed + i * 17);
    norm += amp;
    amp *= 0.5;
  }
  return sum / norm;
}

/* ───────────────────────── 场核心 ───────────────────────── */

export interface WoodFieldOptions {
  readonly species: WoodSpecies;
  /** 每 tile 生长线周期数；缺省取树种值。 */
  readonly rings: number;
  /** 早/晚材对比；缺省取树种值。夹到 [0, 0.35]。 */
  readonly contrast: number;
  /** 相位扰动幅度（cycle）；缺省取树种值。夹到 [0, 1.5]。 */
  readonly meander: number;
  readonly grey: number;
  readonly knotDensity: number;
  readonly baseColor: Rgb;
  readonly greyColor: Rgb;
  readonly bump: number;
  readonly colorVariation: number;
  readonly roughnessVar: number;
  readonly wear: number;
  readonly seed: number;
  readonly boardTone: number;
  /** 拼板条数；0 = 无拼板（单板）。 */
  readonly boards: number;
}

/** 从 `surface.params` 解析完整场选项（兼容旧键：rings / bumpAmp / weathering / colorVariation …）。 */
export function readWoodFieldOptions(
  species: WoodSpecies,
  params: Params,
  defaults: { readonly boards?: number } = {},
): WoodFieldOptions {
  const named = typeof params["species"] === "string" && params["species"].length > 0
    ? woodSpeciesOf(params["species"])
    : species;
  const clamp = (value: number, lo: number, hi: number): number => Math.min(hi, Math.max(lo, value));
  // 旧键语义映射：bumpAmp→bump、weathering→额外灰化、colorVariation→明度起伏、roughnessVar→粗糙起伏。
  const weathering = clamp(readNum(params, "weathering", named.grey), 0, 1);
  return {
    species: named,
    rings: Math.max(1, Math.round(readNum(params, "rings", named.rings))),
    contrast: clamp(readNum(params, "contrast", named.contrast), 0, 0.35),
    meander: clamp(readNum(params, "meander", named.meander), 0, 1.5),
    grey: clamp(readNum(params, "grey", weathering), 0, 1),
    knotDensity: clamp(readNum(params, "knotDensity", named.knot), 0, 1),
    baseColor: readColor(params, "baseColor", named.baseColor),
    greyColor: named.greyColor,
    bump: clamp(readNum(params, "bumpAmp", named.bump), 0, 1),
    colorVariation: clamp(readNum(params, "colorVariation", 0.1), 0, 0.5),
    roughnessVar: clamp(readNum(params, "roughnessVar", 0.08), 0, 0.5),
    wear: clamp(readNum(params, "wear", 0), 0, 1),
    seed: Math.round(readNum(params, "seed", named.seed)),
    boardTone: named.boardTone,
    boards: Math.max(0, Math.round(readNum(params, "boards", defaults.boards ?? 0))),
  };
}

/** 节疤：相位绕流偏转（cycle）与深色核（0..1）。 */
function knotField(
  u: number,
  v: number,
  density: number,
  seed: number,
): { readonly deflect: number; readonly core: number } {
  if (density <= 0) return { deflect: 0, core: 0 };
  // 节疤粗筛格：2×2 张 tile 内至多若干个（避免每贴图满地疤）。
  const cells = 2;
  const cu = Math.floor(u * cells);
  const cv = Math.floor(v * cells);
  const sigmaU = 0.012; // 沿纹略拉长（tile 单位）
  const sigmaV = 0.02;
  let deflect = 0;
  let core = 0;
  for (let oy = -1; oy <= 1; oy++) {
    for (let ox = -1; ox <= 1; ox++) {
      const gx = ((cu + ox) % cells + cells) % cells;
      const gy = ((cv + oy) % cells + cells) % cells;
      const present = hash31(gx, gy, 1, seed);
      if (present >= density * 0.5) continue;
      const jx = 0.25 + 0.5 * hash31(gx, gy, 2, seed);
      const jy = 0.25 + 0.5 * hash31(gx, gy, 3, seed);
      const cx = (cu + ox + jx) / cells;
      const cy = (cv + oy + jy) / cells;
      // 周期最短距离（u/v 各自跨边界）。
      let du = u - cx;
      du -= Math.round(du);
      let dv = v - cy;
      dv -= Math.round(dv);
      const r2 = (du / sigmaU) * (du / sigmaU) + (dv / sigmaV) * (dv / sigmaV);
      if (r2 > 9) continue;
      const g = Math.exp(-r2);
      deflect += 2.2 * g;
      core = Math.max(core, Math.exp(-r2 * 2.25));
    }
  }
  return { deflect, core };
}

export interface WoodFieldDomain {
  /** 晚材带 0..1（1 = 晚材）。 */
  readonly late: number;
  /** 细纤维 0..1（顺纹拉长，主导微法线/粗糙度）。 */
  readonly fiber: number;
  /** 中尺度顺纹色带 0..1。 */
  readonly streak: number;
  /** 风化灰化遮罩 0..1。 */
  readonly grey: number;
  /** 节疤核 0..1。 */
  readonly knot: number;
  /** 板缝 0..1（无拼板恒 0）。 */
  readonly seam: number;
  /** 板间色差（-1..1，无拼板恒 0）。 */
  readonly boardJitter: number;
}

/** 场域采样：所有通道都由这一份中间量派生（预设与通用材质算子共用）。 */
export function woodFieldDomain(u: number, v: number, o: WoodFieldOptions): WoodFieldDomain {
  // 1) 顺纹低频漂移（±meander cycle），横纹只给极小摆动 → 纹线不闭环。
  const warp = (anisoFbm(u, v, 2, 3, 2, o.seed + 3) - 0.5) * 2 * o.meander;
  // 2) 节疤绕流。
  const knot = knotField(u, v, o.knotDensity, o.seed + 29);
  // 3) 相位沿横纹推进。
  const phase = v * o.rings + warp + knot.deflect;
  const t = frac(phase);
  const late = smooth01(0.58, 0.78, t) * (1 - smooth01(0.86, 0.96, t));
  // 4) 纤维：沿纹 2 格 × 横纹 96 格（48:1），两个八度（最高 192 < 512px 奈奎斯特 256）。
  const fiber = anisoFbm(u, v, 2, 96, 2, o.seed + 11);
  // 5) 中尺度顺纹色带。
  const streak = anisoFbm(u, v, 3, 14, 2, o.seed + 23);
  // 6) 风化灰化：低频道斑 × 顺纹条纹调制。
  const greyPatch = smooth01(0.45, 0.85, anisoFbm(u, v, 2, 2, 3, o.seed + 5));
  const greyStreak = 0.6 + 0.4 * anisoFbm(u, v, 4, 18, 2, o.seed + 7);
  const grey = clamp01(greyPatch * greyStreak * o.grey * 1.6);
  // 7) 拼板：板缝 + 板间色差（横向切分）。
  let seam = 0;
  let boardJitter = 0;
  if (o.boards > 0) {
    const bv = v * o.boards;
    const idx = Math.floor(bv) % o.boards;
    const f = bv - Math.floor(bv);
    const d = Math.min(f, 1 - f);
    const half = 0.008; // 板内局部坐标单位（与 features.plankSeam 同口径）
    seam = 1 - smooth01(half, half * 2.75, d);
    boardJitter = (hash31(idx, 0, 0, o.seed + 41) - 0.5) * 2 * o.boardTone;
  }
  return { late, fiber, streak, grey, knot: knot.core, seam, boardJitter };
}

/** 方向性表面采样：`u` 顺纹、`v` 横纹。 */
export function woodFieldSample(u: number, v: number, o: WoodFieldOptions): SurfaceSample {
  const d = woodFieldDomain(u, v, o);
  const [br, bg, bb] = o.baseColor;
  const [gr, gg, gb] = o.greyColor;

  // 早/晚材：晚材更暗但幅度受 contrast 约束（≤0.35）。
  const lateShade = 1 - o.contrast * d.late;
  const fiberTone = 1 + 0.1 * (d.fiber - 0.5);
  const streakTone = 1 + o.colorVariation * 2 * (d.streak - 0.5);
  const wearTone = 1 + o.wear * 0.1;
  let tone = lateShade * fiberTone * streakTone * wearTone * (1 + d.boardJitter);

  // 灰化：朝灰化目标色混合（保留少量晚材明暗结构）。
  const greyW = clamp01(d.grey);
  const greyShade = 0.85 + 0.15 * lateShade;
  let r = mixN(br * tone, gr * greyShade, greyW);
  let g = mixN(bg * tone, gg * greyShade, greyW);
  let b = mixN(bb * tone, gb * greyShade, greyW);
  // 节疤核：朝深褐压。
  const knotW = clamp01(d.knot * 0.7);
  r = mixN(r, gr * 0.55, knotW);
  g = mixN(g, gg * 0.45, knotW);
  b = mixN(b, gb * 0.35, knotW);
  // 板缝压暗。
  const seamMul = 1 - d.seam * 0.55;
  r = clamp01(r * seamMul);
  g = clamp01(g * seamMul);
  b = clamp01(b * seamMul);

  const roughMid = (o.species.roughRange[0] + o.species.roughRange[1]) * 0.5;
  const rough = clamp01(
    roughMid + (d.late - 0.5) * 0.12 + (d.fiber - 0.5) * o.roughnessVar * 2 + d.grey * 0.08 - d.knot * 0.1,
  );

  const height = clamp01(
    0.5 +
      o.bump * (0.55 * (d.late - 0.5) + 0.32 * (d.fiber - 0.5) + 0.13 * (d.streak - 0.5)) -
      d.knot * 0.3 -
      d.seam * 0.4,
  );
  const ao = clamp01(1 - d.knot * 0.12 - d.seam * 0.5);

  return { r: clamp01(r), g: clamp01(g), b: clamp01(b), height, rough, metal: 0, ao };
}

/** 通用材质算子信号（0..1）：晚材带为主要结构，少量纤维混入，供 `woodField` op 复用。 */
export function woodFieldSignal(u: number, v: number, o: WoodFieldOptions): number {
  const d = woodFieldDomain(u, v, o);
  return clamp01(0.5 + (d.late - 0.35) * 0.5 + (d.fiber - 0.5) * 0.12 - d.knot * 0.3);
}

/**
 * 预设工厂：`species` 定树种，`params` 走 `surface.params` 同口径键。
 * `defaults.boards` 给拼板类预设（wood_boards）兜底板数。
 */
export function woodField(
  species: string,
  params: Params,
  defaults: { readonly boards?: number } = {},
): SurfaceFn {
  const options = readWoodFieldOptions(woodSpeciesOf(species), params, defaults);
  return (u, v) => woodFieldSample(u, v, options);
}
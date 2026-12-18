/**
 * 石材配方：石垣砌石（stone_masonry）、切石/细凿面（stone_dressed）、
 * 天然岩体（natural_rock）、多尺度砾石床（gravel_bed）。
 *
 * 设计口径（与《石垣石材体系-仅材质优化与种类扩展方案-2026-12-18》一致）：
 * - 所有采样都在 0..1 UV 上按整数周期平铺，贴图无缝；
 * - 颜色全程线性空间（`#rrggbb` → `lithology.ts` 已转线性，不再二次 gamma）；
 * - albedo / height / rough / ao 由"砌法形状 × 岩种微结构 × 状态层"叠加，
 *   状态参数（moss/wet/soot/spall/wear/lichen/streak/chip）每个都有可见且可测的响应；
 * - 预设只接受白名单参数，未知键直接报错，避免"写着没生效"的死参数混进配方。
 */

import { clamp01, hash21, mixN, smooth01, tileFbm, voronoi2 } from "../noise.js";
import { anisotropicFbm, crackBand } from "../features.js";
import { readColor, readInt, readNum, readString, type Params, type Rgb } from "../params.js";
import type { PresetFactory, SurfaceFn } from "./types.js";
import {
  isLithologyName,
  LITHOLOGIES,
  lithologyOf,
  type LithologyProfile,
} from "../lithology.js";

/* ───────────────────────── 参数白名单 ───────────────────────── */

const COMMON_KEYS = [
  "lithology",
  "baseColor",
  "seed",
  "grain",
  "dirt",
  "chisel",
  "roughShift",
  "chip",
  "moss",
  "wet",
  "soot",
  "spall",
  "wear",
  "lichen",
  "streak",
] as const;

const BLOCK_KEYS = ["assortment", "blockLum", "blockHue"] as const;

/** 每个石材预设允许的参数键（也是配方/运行时参数校验的白名单）。 */
export const STONE_PARAM_KEYS: Readonly<Record<string, readonly string[]>> = {
  stone_masonry: [
    ...COMMON_KEYS,
    ...BLOCK_KEYS,
    "layout",
    "cells",
    "jointWidth",
    "bevel",
    "heightShift",
  ],
  stone_dressed: [...COMMON_KEYS, "bump", "pit", "crack"],
  natural_rock: [
    ...COMMON_KEYS,
    ...BLOCK_KEYS,
    "strata",
    "strataFreq",
    "fracture",
    "erosion",
  ],
  gravel_bed: [
    ...COMMON_KEYS,
    ...BLOCK_KEYS,
    "cells",
    "jointWidth",
    "bevel",
    "heightShift",
    "smallStone",
  ],
};

function assertKnownParams(preset: string, params: Params, allowed: readonly string[]): void {
  const known = new Set(allowed);
  const unknown = Object.keys(params).filter((key) => !known.has(key));
  if (unknown.length > 0) {
    throw new Error(`预设 ${preset} 不支持参数: ${unknown.join(", ")}`);
  }
}

/* ───────────────────────── 取值辅助 ───────────────────────── */

function numParam(params: Params, key: string, fallback: number, min: number, max: number): number {
  return Math.min(max, Math.max(min, readNum(params, key, fallback)));
}

function optionalBaseColor(params: Params): Rgb | null {
  if (params.baseColor === undefined || params.baseColor === null) return null;
  return readColor(params, "baseColor", [0.25, 0.24, 0.21] as Rgb);
}

function readSeed(params: Params, fallback: number): number {
  return readInt(params, "seed", fallback);
}

interface AssortEntry {
  readonly lith: LithologyProfile;
  readonly weight: number;
  readonly darken: number;
}

function parseAssortment(params: Params, preset: string): AssortEntry[] | null {
  const raw = params.assortment;
  if (raw === undefined || raw === null) return null;

  const parsed: { name: string; weight: number; darken: number }[] = [];
  const push = (name: string, weight: number, darken: number): void => {
    if (!isLithologyName(name)) {
      throw new Error(`预设 ${preset} 的 assortment 含未知岩种 "${name}"`);
    }
    parsed.push({ name, weight: Math.max(0, weight), darken });
  };

  if (typeof raw === "string") {
    for (const chunk of raw.split(/[,;]/)) {
      const [name, weightRaw, darkenRaw] = chunk.split(":").map((s) => s.trim());
      if (!name) continue;
      push(name, weightRaw ? Number(weightRaw) : 1, darkenRaw ? Number(darkenRaw) : 0);
    }
  } else if (Array.isArray(raw)) {
    for (const item of raw) {
      if (typeof item === "string") {
        const [name, weightRaw, darkenRaw] = item.split(":").map((s) => s.trim());
        if (!name) continue;
        push(name, weightRaw ? Number(weightRaw) : 1, darkenRaw ? Number(darkenRaw) : 0);
      } else if (item && typeof item === "object") {
        const rec = item as Record<string, unknown>;
        const name = String(rec.lithology ?? rec.name ?? "").trim();
        if (!name) continue;
        const weight = Number(rec.weight ?? 1);
        const darken = Number(rec.darken ?? 0);
        push(name, Number.isFinite(weight) ? weight : 1, Number.isFinite(darken) ? darken : 0);
      }
    }
  }

  const total = parsed.reduce((sum, item) => sum + item.weight, 0);
  if (parsed.length === 0 || total <= 0) {
    throw new Error(`预设 ${preset} 的 assortment 为空或权重全为 0`);
  }
  return parsed.map((item) => ({
    lith: LITHOLOGIES[item.name as keyof typeof LITHOLOGIES],
    weight: item.weight / total,
    darken: item.darken,
  }));
}

function pickAssortment(
  entries: readonly AssortEntry[],
  cellId: number,
  seed: number,
): AssortEntry {
  if (entries.length === 1) return entries[0];
  const roll = hash21(cellId, seed ^ 0x9e37);
  let acc = 0;
  for (const entry of entries) {
    acc += entry.weight;
    if (roll <= acc) return entry;
  }
  return entries[entries.length - 1];
}

/* ───────────────────────── 周期斑点（无缝） ───────────────────────── */

/**
 * 周期版格点斑点：hash 用格点索引对 freq 取模，位置用未取模索引求距离，
 * 保证 u/v 跨 0↔1 时同一处斑点连续（features.cellSpots 的 hash 不取模，跨缝会断）。
 */
function pSpots(
  u: number,
  v: number,
  freq: number,
  cover: number,
  radius: number,
  seed: number,
): number {
  const f = Math.max(4, Math.round(freq));
  const x = wrap01(u) * f;
  const y = wrap01(v) * f;
  const ix = Math.floor(x);
  const iy = Math.floor(y);
  const wrap = (n: number): number => ((n % f) + f) % f;
  let acc = 0;
  for (let oy = -1; oy <= 1; oy++) {
    for (let ox = -1; ox <= 1; ox++) {
      const cx = ix + ox;
      const cy = iy + oy;
      const wx = wrap(cx);
      const wy = wrap(cy);
      if (hash21(wx + seed * 131, wy + seed * 17) > cover) continue;
      const jx = hash21(wx + 17 + seed, wy + 31);
      const jy = hash21(wx + 53, wy + 7 + seed);
      const dx = x - (cx + 0.5 + (jx - 0.5) * 0.7);
      const dy = y - (cy + 0.5 + (jy - 0.5) * 0.7);
      const d = Math.hypot(dx, dy);
      acc = Math.max(acc, 1 - smooth01(radius * 0.55, radius, d));
    }
  }
  return clamp01(acc);
}

/* ───────────────────────── 岩种微结构 ───────────────────────── */

interface MicroResult {
  dark: number;
  light: number;
  height: number;
  rough: number;
}

function lithMicro(lith: LithologyProfile, u: number, v: number, seed: number): MicroResult {
  const s = lith.textureStrength;
  switch (lith.texture) {
    case "mica": {
      const mica = pSpots(u, v, 150, 0.34, 0.24, seed + 61);
      const quartz = pSpots(u, v, 110, 0.22, 0.22, seed + 62);
      return {
        dark: mica * 0.16 * s,
        light: quartz * 0.14 * s,
        height: (quartz - mica) * 0.05 * s,
        rough: (mica * 0.06 - quartz * 0.08) * s,
      };
    }
    case "vesicles": {
      const pores = pSpots(u, v, 88, 0.34, 0.24, seed + 63);
      const flow = anisotropicFbm(u, v, 3, 26, 2, seed + 41) - 0.5;
      return {
        dark: pores * 0.28 * s + Math.max(0, -flow) * 0.12 * s,
        light: Math.max(0, flow) * 0.08 * s,
        height: -pores * 0.14 * s + flow * 0.05 * s,
        rough: pores * 0.08 * s,
      };
    }
    case "strata": {
      const band = anisotropicFbm(u, v, 3, 48, 3, seed + 43) - 0.5;
      return {
        dark: Math.max(0, -band) * 0.22 * s,
        light: Math.max(0, band) * 0.16 * s,
        height: band * 0.09 * s,
        rough: Math.abs(band) * 0.1 * s,
      };
    }
    case "pores": {
      const pores = pSpots(u, v, 95, 0.5, 0.3, seed + 64);
      const pores2 = pSpots(u, v, 170, 0.35, 0.2, seed + 65);
      return {
        dark: (pores * 0.26 + pores2 * 0.14) * s,
        light: 0,
        height: -(pores * 0.16 + pores2 * 0.07) * s,
        rough: pores * 0.07 * s,
      };
    }
    case "fine": {
      const fine = tileFbm(u, v, 140, 3, seed + 47) - 0.5;
      return {
        dark: Math.max(0, -fine) * 0.1 * s,
        light: Math.max(0, fine) * 0.09 * s,
        height: fine * 0.05 * s,
        rough: 0,
      };
    }
    case "fossils": {
      const shells = pSpots(u, v, 55, 0.18, 0.18, seed + 66);
      const pits = pSpots(u, v, 130, 0.2, 0.2, seed + 67);
      return {
        dark: pits * 0.18 * s,
        light: shells * 0.18 * s,
        height: (shells - pits) * 0.07 * s,
        rough: pits * 0.05 * s,
      };
    }
  }
}

/* ───────────────────────── 状态层 ───────────────────────── */

interface StoneState {
  seed: number;
  grain: number;
  dirt: number;
  chisel: number;
  roughShift: number;
  chip: number;
  moss: number;
  wet: number;
  soot: number;
  spall: number;
  wear: number;
  lichen: number;
  streak: number;
}

function readState(params: Params): StoneState {
  return {
    seed: readSeed(params, 17),
    grain: numParam(params, "grain", 1, 0.25, 3),
    dirt: numParam(params, "dirt", 0.5, 0, 1),
    chisel: numParam(params, "chisel", 0, 0, 1),
    roughShift: numParam(params, "roughShift", 0, -0.25, 0.25),
    chip: numParam(params, "chip", 0.35, 0, 1),
    moss: numParam(params, "moss", 0, 0, 1),
    wet: numParam(params, "wet", 0, 0, 1),
    soot: numParam(params, "soot", 0, 0, 1),
    spall: numParam(params, "spall", 0, 0, 1),
    wear: numParam(params, "wear", 0, 0, 1),
    lichen: numParam(params, "lichen", 0, 0, 1),
    streak: numParam(params, "streak", 0, 0, 1),
  };
}

interface CoreAccum {
  r: number;
  g: number;
  b: number;
  height: number;
  rough: number;
  ao: number;
}

const DIRT_COLOR: Rgb = [0.095, 0.08, 0.058];
const MOSS_COLOR: Rgb = [0.105, 0.128, 0.06];
const CHIP_COLOR: Rgb = [0.36, 0.335, 0.29];
const FRESH_COLOR: Rgb = [0.4, 0.38, 0.34];
const LICHEN_COLOR: Rgb = [0.28, 0.3, 0.23];

/**
 * 叠加状态层（共享同一条叠层顺序：崩边 → 剥落 → 磨损 → 烟熏 → 水痕 → 苔藓 → 地衣 → 湿润）。
 * `edge` 为砌缝距离信号（0 在缝中心，1 在块心）；切石/天然岩传 undefined。
 */
function applyStoneState(
  u: number,
  v: number,
  st: StoneState,
  seed: number,
  core: CoreAccum,
  edge: number | undefined,
): CoreAccum {
  let { r, g, b, height, rough, ao } = core;
  const proximity = edge === undefined ? 0.55 : 1 - smooth01(0, 0.22, edge);
  const crown = edge === undefined ? 1 : smooth01(0.02, 0.4, edge);
  const grainFreq = Math.round(120 * st.grain);
  const fine = tileFbm(u, v, Math.max(16, grainFreq), 2, seed + 7) - 0.5;
  const midFine = tileFbm(u, v, 34, 2, seed + 17) - 0.5;

  // 细颗粒（所有石头都有，只是强度随 grain）
  r *= 1 + fine * 0.18 + midFine * 0.12;
  g *= 1 + fine * 0.18 + midFine * 0.12;
  b *= 1 + fine * 0.18 + midFine * 0.12;
  height += fine * 0.26 + midFine * 0.2;
  rough += fine * 0.1 + midFine * 0.07;

  // 砌缝/节理处整体压暗：即使 dirt=0 也要有可见的缝阴影
  if (edge !== undefined) {
    const seam = 1 - smooth01(0.02, 0.2, edge);
    const seamK = seam * (0.22 + 0.5 * st.dirt);
    r *= 1 - seamK * 0.62;
    g *= 1 - seamK * 0.6;
    b *= 1 - seamK * 0.56;
    rough = mixN(rough, 0.95, seam * 0.5);
    ao -= seam * 0.18;
  }

  // 凿痕
  if (st.chisel > 0.001) {
    const chisel = anisotropicFbm(u, v, Math.max(8, Math.round(140 * st.grain)), 10, 3, seed + 37) - 0.5;
    const k = st.chisel;
    r *= 1 + chisel * 0.08 * k;
    g *= 1 + chisel * 0.08 * k;
    b *= 1 + chisel * 0.08 * k;
    height += chisel * 0.08 * k;
    rough += chisel * 0.06 * k;
  }

  // 缝内积垢
  if (edge !== undefined && st.dirt > 0.001) {
    const mid = tileFbm(u, v, 14, 4, seed + 9);
    const dirtMask = (1 - smooth01(0.05, 0.3, edge)) * st.dirt * (0.55 + 0.45 * mid);
    const k = clamp01(dirtMask);
    r = mixN(r, DIRT_COLOR[0] * (0.7 + 0.5 * mid), k * 0.8);
    g = mixN(g, DIRT_COLOR[1] * (0.7 + 0.5 * mid), k * 0.8);
    b = mixN(b, DIRT_COLOR[2] * (0.7 + 0.5 * mid), k * 0.8);
    rough = mixN(rough, 0.96, k * 0.5);
    ao -= k * 0.08;
  }

  // 崩边（块缘缺口）与剥落（块面片状掉皮）
  let chipMask = 0;
  if (st.chip > 0.001) {
    const chipNoise = tileFbm(u, v, 22, 3, seed + 19);
    if (edge !== undefined) {
      const rim = smooth01(0.04, 0.12, edge) * (1 - smooth01(0.12, 0.3, edge));
      chipMask = rim * smooth01(0.56, 0.8, chipNoise) * st.chip;
    } else {
      chipMask = smooth01(0.66, 0.86, chipNoise) * st.chip * 0.7;
    }
    r = mixN(r, CHIP_COLOR[0], chipMask * 0.55);
    g = mixN(g, CHIP_COLOR[1], chipMask * 0.55);
    b = mixN(b, CHIP_COLOR[2], chipMask * 0.55);
    height -= chipMask * 0.1;
    rough -= chipMask * 0.07;
    ao -= chipMask * 0.18;
  }

  let spallMask = 0;
  if (st.spall > 0.001) {
    const spallField = tileFbm(u, v, 8, 3, seed + 29);
    spallMask =
      smooth01(0.46, 0.7, spallField + (st.spall - 0.3) * 0.1) *
      st.spall *
      (0.35 + 0.65 * crown);
    const patch = smooth01(0.35, 0.7, tileFbm(u, v, 26, 2, seed + 31));
    const k = clamp01(spallMask * (0.55 + 0.45 * patch));
    r = mixN(r, FRESH_COLOR[0], k * 0.55);
    g = mixN(g, FRESH_COLOR[1], k * 0.55);
    b = mixN(b, FRESH_COLOR[2], k * 0.55);
    height -= k * 0.11;
    rough -= k * 0.08;
    ao -= k * 0.15;
  }

  // 磨损（走动/抚摸面）：磨光 + 微亮
  if (st.wear > 0.001) {
    const wearMask = st.wear * (0.4 + 0.6 * crown);
    r *= 1 + wearMask * 0.06;
    g *= 1 + wearMask * 0.06;
    b *= 1 + wearMask * 0.06;
    rough = mixN(rough, Math.max(0.3, rough - 0.22), wearMask);
    height -= wearMask * 0.02;
  }

  // 烟熏（火焚/炊烟）与竖向水痕
  if (st.soot > 0.001) {
    const sootField = smooth01(0.35, 0.7, tileFbm(u, v, 4, 3, seed + 23));
    const k = st.soot * sootField * 0.45;
    r *= 1 - k;
    g *= 1 - k * 0.95;
    b *= 1 - k * 0.9;
    rough += k * 0.08;
    ao -= k * 0.08;
  }
  if (st.streak > 0.001) {
    const streakField = smooth01(0.55, 0.82, anisotropicFbm(u, v, 26, 3, 3, seed + 23));
    const k = st.streak * streakField * (edge === undefined ? 0.75 : 1 - smooth01(0.02, 0.18, edge));
    r *= 1 - k * 0.22;
    g *= 1 - k * 0.2;
    b *= 1 - k * 0.16;
    rough -= k * 0.06;
  }

  // 苔藓（缝边/低处更密）
  let mossMask = 0;
  if (st.moss > 0.001) {
    const mossField = smooth01(0.48, 0.78, tileFbm(u, v, 6, 4, seed + 11));
    const mossFine = 0.55 + 0.45 * tileFbm(u, v, 48, 2, seed + 13);
    mossMask = clamp01(mossField * mossFine * (0.25 + 0.75 * proximity) * st.moss);
    r = mixN(r, MOSS_COLOR[0], mossMask * 0.62);
    g = mixN(g, MOSS_COLOR[1], mossMask * 0.62);
    b = mixN(b, MOSS_COLOR[2], mossMask * 0.62);
    rough = mixN(rough, 0.96, mossMask * 0.75);
    height += mossMask * 0.03;
  }

  // 地衣（浅灰绿斑点）
  if (st.lichen > 0.001) {
    const spots = pSpots(u, v, 60, 0.32, 0.26, seed + 68);
    const field = smooth01(0.5, 0.78, tileFbm(u, v, 5, 4, seed + 33));
    const lichenMask = clamp01(spots * field * st.lichen * (0.45 + 0.55 * crown));
    r = mixN(r, LICHEN_COLOR[0], lichenMask * 0.5);
    g = mixN(g, LICHEN_COLOR[1], lichenMask * 0.5);
    b = mixN(b, LICHEN_COLOR[2], lichenMask * 0.5);
    rough = mixN(rough, 0.9, lichenMask * 0.4);
    height += lichenMask * 0.012;
  }

  // 湿润（最后叠：压暗 + 降粗糙）
  if (st.wet > 0.001) {
    const wetMask = clamp01(st.wet * (0.6 + 0.4 * smooth01(0.3, 0.7, tileFbm(u, v, 3, 3, seed + 39))));
    const k = 1 - 0.32 * wetMask;
    r *= k;
    g *= k;
    b *= k;
    rough = Math.max(0.32, rough - 0.22 * wetMask);
  }

  return { r, g, b, height, rough, ao };
}

function finish(
  core: CoreAccum,
  st: StoneState,
  edge: number | undefined,
  u: number,
  v: number,
): { r: number; g: number; b: number; height: number; rough: number; metal: number; ao: number } {
  const out = applyStoneState(u, v, st, st.seed, core, edge);
  return {
    r: clamp01(out.r),
    g: clamp01(out.g),
    b: clamp01(out.b),
    height: clamp01(out.height),
    rough: clamp01(out.rough),
    metal: 0,
    ao: clamp01(out.ao),
  };
}

function wrap01(x: number): number {
  const f = x - Math.floor(x);
  return f < 0 ? f + 1 : f;
}

/* ───────────────────────── 砌石场 ───────────────────────── */

interface MasonryField {
  edge: number;
  cellId: number;
}

function masonryField(
  layout: string,
  u: number,
  v: number,
  cells: number,
  seed: number,
): MasonryField {
  if (layout === "coursed" || layout === "ashlar") {
    const isAshlar = layout === "ashlar";
    const rows = isAshlar ? Math.max(3, Math.round(cells * 1.5)) : Math.max(3, Math.round(cells * 1.25));
    const warpAmp = isAshlar ? 0.0015 : 0.012;
    const warpedU = u + (tileFbm(u, v, 4, 2, seed + 5) - 0.5) * warpAmp;
    const warpedV = v + (tileFbm(u, v, 3, 2, seed + 3) - 0.5) * warpAmp * 1.3;
    const rv = wrap01(warpedV) * rows;
    const row = Math.floor(rv) % rows;
    const fv = rv - Math.floor(rv);
    const rowH = hash21(row + 13, seed + 71);
    const cols = isAshlar ? Math.max(2, cells) : 2 + Math.floor(rowH * 2.999);
    const off = isAshlar ? (row % 2) * 0.5 : rowH * 0.9;
    const fu = wrap01(warpedU) * cols + off;
    const col = ((Math.floor(fu) % cols) + cols) % cols;
    const fracU = fu - Math.floor(fu);
    const du = Math.min(fracU, 1 - fracU) / cols;
    const dv = Math.min(fv, 1 - fv) / rows;
    const edge = clamp01(2 * Math.min(du * cols, dv * rows));
    const cellId = (row * 131 + col * 17 + rows * 7919) | 0;
    return { edge, cellId };
  }

  // rubble / slab：域扭曲后的周期 Voronoi 砌块
  const isSlab = layout === "slab";
  const c = isSlab ? Math.max(1, Math.round(cells * 0.5)) : Math.max(2, Math.round(cells));
  const warpU = (tileFbm(u, v, 3, 2, seed + 3) - 0.5) * (isSlab ? 0.2 : 0.34);
  const warpV = (tileFbm(u, v, 3, 2, seed + 5) - 0.5) * (isSlab ? 0.2 : 0.34);
  const x = u * c + warpU;
  const y = v * c + warpV;
  const cell = voronoi2(x, y, c, seed, isSlab ? 0.7 : 0.95);
  const edge = clamp01((cell.f2 - cell.f1) / 0.55);
  return { edge, cellId: cell.id };
}

/* ───────────────────────── stone_masonry ───────────────────────── */

const MASONRY_LAYOUTS = new Set(["rubble", "coursed", "ashlar", "slab"]);

const stoneMasonry: PresetFactory = (params: Params): SurfaceFn => {
  assertKnownParams("stone_masonry", params, STONE_PARAM_KEYS.stone_masonry);
  const st = readState(params);
  const layoutRaw = readString(params, "layout", "rubble");
  if (!MASONRY_LAYOUTS.has(layoutRaw)) {
    throw new Error(`stone_masonry 不支持 layout="${layoutRaw}"（可选 rubble/coursed/ashlar/slab）`);
  }
  const layout = layoutRaw;
  const cells = numParam(params, "cells", layout === "slab" ? 4 : 4, 1.5, 12);
  const jointWidth = numParam(params, "jointWidth", layout === "slab" ? 0.095 : 0.075, 0.02, 0.2);
  const bevel = numParam(params, "bevel", 0.55, 0.1, 1);
  const heightShift = numParam(params, "heightShift", 0, -0.2, 0.2);
  const blockLum = numParam(params, "blockLum", 0.34, 0, 0.45);
  const blockHue = numParam(params, "blockHue", 0.032, 0, 0.08);
  const explicitBase = optionalBaseColor(params);
  const lithNameRaw = params.lithology;
  if (lithNameRaw !== undefined && lithNameRaw !== null) {
    if (!isLithologyName(String(lithNameRaw))) {
      throw new Error(`stone_masonry 未知岩种 "${String(lithNameRaw)}"`);
    }
  }
  const defaultLith = lithologyOf(lithNameRaw === undefined ? undefined : String(lithNameRaw));
  const assortment = parseAssortment(params, "stone_masonry") ?? [
    { lith: defaultLith, weight: 1, darken: 0 },
  ];
  const seed = st.seed;

  return (u, v) => {
    const field = masonryField(layout, u, v, cells, seed);
    const edge = field.edge;
    const entry = pickAssortment(assortment, field.cellId, seed + 555);
    const lith = entry.lith;

    const h1 = hash21(field.cellId, seed + 101);
    const h2 = hash21(field.cellId, seed + 211);
    const h3 = hash21(field.cellId, seed + 307);

    const joint = 1 - smooth01(jointWidth * 0.6, jointWidth * 1.8, edge);
    const crown = smooth01(jointWidth, 0.42, edge);

    const base = explicitBase ?? lith.baseColor;
    const lumScale = blockLum * (lith.lumSpread / 0.1);
    const lum = 1 + (h1 - 0.5) * 2 * lumScale;
    const darken = 1 - entry.darken;
    const hue = (h2 - 0.5) * 2 * blockHue;

    let r = base[0] * lum * darken;
    let g = base[1] * lum * darken;
    let b = base[2] * lum * darken;
    r *= 1 + hue * 1.5;
    g *= 1 + hue * 0.25;
    b *= 1 - hue * 1.5;

    const micro = lithMicro(lith, u, v, seed);
    const mid = tileFbm(u, v, 14, 3, seed + 9);
    const macro = tileFbm(u, v, 3, 3, seed + 11);
    const faceShade = 0.58 + 0.5 * mid + 0.28 * (macro - 0.5);

    r = r * faceShade * (1 - micro.dark) + r * micro.light;
    g = g * faceShade * (1 - micro.dark) + g * micro.light;
    b = b * faceShade * (1 - micro.dark) + b * micro.light;

    const mode = 0.15 + 0.7 * h3;
    const roughCell =
      mixN(lith.roughRange[0], lith.roughRange[1], mode) +
      (h3 - 0.5) * 0.1 +
      (mid - 0.5) * 0.16 +
      st.roughShift;

    let height =
      0.1 +
      0.06 * joint +
      crown * (0.32 + 0.36 * bevel + heightShift + (h1 - 0.5) * 0.16) +
      micro.height +
      (mid - 0.5) * 0.1;
    let rough = roughCell + micro.rough * 0.8 + joint * 0.08;
    let ao = 1 - joint * 0.62 - (1 - crown) * 0.1 - (1 - faceShade) * 0.15 - micro.dark * 0.4;

    const out = finish({ r, g, b, height, rough, ao }, st, edge, u, v);
    return out;
  };
};

/* ───────────────────────── stone_dressed ───────────────────────── */

const stoneDressed: PresetFactory = (params: Params): SurfaceFn => {
  assertKnownParams("stone_dressed", params, STONE_PARAM_KEYS.stone_dressed);
  const st = readState(params);
  const bump = numParam(params, "bump", 0.5, 0, 1);
  const pit = numParam(params, "pit", 0.4, 0, 1);
  const crack = numParam(params, "crack", 0.2, 0, 1);
  const explicitBase = optionalBaseColor(params);
  const lithNameRaw = params.lithology;
  if (lithNameRaw !== undefined && lithNameRaw !== null && !isLithologyName(String(lithNameRaw))) {
    throw new Error(`stone_dressed 未知岩种 "${String(lithNameRaw)}"`);
  }
  const lith = lithologyOf(lithNameRaw === undefined ? undefined : String(lithNameRaw));
  const seed = st.seed;

  return (u, v) => {
    const base = explicitBase ?? lith.baseColor;
    const macro = tileFbm(u, v, 3, 3, seed + 1);
    const mid = tileFbm(u, v, 12, 3, seed + 2);
    const macroFine = tileFbm(u, v, 24, 3, seed + 4);
    const stain = smooth01(0.52, 0.8, tileFbm(u, v, 5, 3, seed + 5));
    const stain2 = smooth01(0.5, 0.78, tileFbm(u, v, 9, 2, seed + 6));
    const micro = lithMicro(lith, u, v, seed);
    const pits = pSpots(u, v, 90, 0.24, 0.2, seed + 69) * pit;
    const crackMask =
      crackBand(u, v, 4, 0.012, seed + 13) *
      smooth01(0.42, 0.6, tileFbm(u, v, 3, 2, seed + 17)) *
      crack;
    const chiselBand = anisotropicFbm(u, v, Math.max(8, Math.round(130 * st.grain)), 10, 3, seed + 37) - 0.5;

    const hue = (macro - 0.5) * 0.1;
    const lum =
      (0.56 + 0.52 * mid + 0.4 * (macro - 0.5) + 0.28 * (macroFine - 0.5) + chiselBand * 0.45 * st.chisel) *
      (1 - stain * 0.46 - stain2 * 0.26 - pits * 0.45 - crackMask * 0.5);
    let r = base[0] * lum * (1 + hue * 1.2) * (1 - micro.dark) + base[0] * micro.light;
    let g = base[1] * lum * (1 + hue * 0.2) * (1 - micro.dark) + base[1] * micro.light;
    let b = base[2] * lum * (1 - hue * 1.2) * (1 - micro.dark) + base[2] * micro.light;
    r *= 1 - pits * 0.4 - crackMask * 0.4;
    g *= 1 - pits * 0.4 - crackMask * 0.4;
    b *= 1 - pits * 0.38 - crackMask * 0.4;

    const rough0 =
      mixN(lith.roughRange[0], lith.roughRange[1], 0.1 + 0.8 * macro) +
      (mid - 0.5) * 0.22 +
      (macroFine - 0.5) * 0.16 +
      stain * 0.12 +
      st.roughShift;
    const height =
      0.55 +
      (macro - 0.5) * 0.48 * bump +
      chiselBand * 1.0 * st.chisel +
      (mid - 0.5) * 0.26 * bump +
      (macroFine - 0.5) * 0.4 +
      micro.height * 2.4 +
      pits * -0.24 -
      crackMask * 0.32;
    const rough =
      rough0 +
      micro.rough * 1.4 +
      chiselBand * 0.32 * st.chisel +
      pits * 0.16 -
      macroFine * 0.12;
    const ao = 1 - pits * 0.3 - crackMask * 0.45 - (1 - mid) * 0.1;

    return finish({ r, g, b, height, rough, ao }, st, undefined, u, v);
  };
};

/* ───────────────────────── natural_rock ───────────────────────── */

const naturalRock: PresetFactory = (params: Params): SurfaceFn => {
  assertKnownParams("natural_rock", params, STONE_PARAM_KEYS.natural_rock);
  const st = readState(params);
  const strata = numParam(params, "strata", 0.55, 0, 1);
  const strataFreq = Math.round(numParam(params, "strataFreq", 8, 3, 24));
  const fracture = numParam(params, "fracture", 0.45, 0, 1);
  const erosion = numParam(params, "erosion", 0.4, 0, 1);
  const blockLum = numParam(params, "blockLum", 0.1, 0, 0.3);
  const blockHue = numParam(params, "blockHue", 0.024, 0, 0.08);
  const explicitBase = optionalBaseColor(params);
  const lithNameRaw = params.lithology;
  if (lithNameRaw !== undefined && lithNameRaw !== null && !isLithologyName(String(lithNameRaw))) {
    throw new Error(`natural_rock 未知岩种 "${String(lithNameRaw)}"`);
  }
  const defaultLith = lithologyOf(lithNameRaw === undefined ? undefined : String(lithNameRaw));
  const assortment = parseAssortment(params, "natural_rock") ?? [
    { lith: defaultLith, weight: 1, darken: 0 },
  ];
  const seed = st.seed;

  // 岩体节理用周期 Voronoi：块面 + 裂隙
  const jointCells = 4;
  return (u, v) => {
    const warp = (tileFbm(u, v, 3, 3, seed + 2) - 0.5) * 0.5;
    const vv = u * jointCells + warp;
    const vw = v * jointCells + warp * 0.8;
    const cell = voronoi2(vv, vw, jointCells, seed + 7, 0.9);
    const edge = clamp01((cell.f2 - cell.f1) / 0.55);
    const entry = pickAssortment(assortment, cell.id, seed + 555);
    const lith = entry.lith;

    const h1 = hash21(cell.id, seed + 101);
    const h2 = hash21(cell.id, seed + 211);
    const h3 = hash21(cell.id, seed + 307);
    const base = explicitBase ?? lith.baseColor;
    const lum = 1 + (h1 - 0.5) * 2 * blockLum * (lith.lumSpread / 0.1);
    const hue = (h2 - 0.5) * 2 * blockHue;

    // 层理（沿 u 方向的沉积带，可扭曲）
    const strataWarp = tileFbm(u, v, 4, 3, seed + 51) - 0.5;
    const strataWave = 0.5 + 0.5 * Math.sin((v * strataFreq + strataWarp * 1.5) * Math.PI * 2);
    const ridge = 1 - Math.abs(2 * tileFbm(u, v, 6, 3, seed + 5) - 1);
    const micro = lithMicro(lith, u, v, seed);
    const mid = tileFbm(u, v, 12, 3, seed + 9);
    const fine = tileFbm(u, v, 80, 2, seed + 15) - 0.5;

    const facet = smooth01(0.03, 0.36, edge);
    const crack =
      (1 - smooth01(0.02, 0.1, edge)) * fracture +
      crackBand(u, v, 5, 0.018, seed + 23) *
        smooth01(0.4, 0.62, tileFbm(u, v, 3, 3, seed + 27)) *
        fracture *
        0.7;
    const crackMask = clamp01(crack);
    const pit = pSpots(u, v, 70, 0.3, 0.26, seed + 70) * erosion;

    let r = base[0] * lum * (1 + hue * 1.4);
    let g = base[1] * lum * (1 + hue * 0.2);
    let b = base[2] * lum * (1 - hue * 1.4);
    const strataTone = 1 + (strataWave - 0.5) * 0.4 * strata;
    const shade = (0.74 + 0.3 * mid) * strataTone * (0.84 + 0.24 * ridge);
    r = r * shade * (1 - micro.dark) + r * micro.light;
    g = g * shade * (1 - micro.dark) + g * micro.light;
    b = b * shade * (1 - micro.dark) + b * micro.light;
    r *= 1 - crackMask * 0.6 - pit * 0.32;
    g *= 1 - crackMask * 0.6 - pit * 0.32;
    b *= 1 - crackMask * 0.56 - pit * 0.32;

    const rough0 =
      mixN(lith.roughRange[0], lith.roughRange[1], 0.15 + 0.7 * h3) +
      (mid - 0.5) * 0.14 +
      st.roughShift;
    const height =
      0.16 +
      facet * (0.46 + (h1 - 0.5) * 0.16) +
      ridge * 0.22 +
      (strataWave - 0.5) * 0.2 * strata +
      (mid - 0.5) * 0.14 +
      micro.height +
      fine * 0.1 -
      crackMask * 0.28 -
      pit * 0.12;
    const rough = rough0 + micro.rough * 1.2 + Math.abs(fine) * 0.12;
    const ao = 1 - crackMask * 0.55 - (1 - facet) * 0.16 - pit * 0.22 - (1 - shade) * 0.25;

    return finish({ r, g, b, height, rough, ao }, st, edge, u, v);
  };
};

/* ───────────────────────── gravel_bed ───────────────────────── */

const gravelBed: PresetFactory = (params: Params): SurfaceFn => {
  assertKnownParams("gravel_bed", params, STONE_PARAM_KEYS.gravel_bed);
  const st = readState(params);
  const cells = Math.round(numParam(params, "cells", 14, 4, 30));
  const jointWidth = numParam(params, "jointWidth", 0.07, 0.02, 0.2);
  const bevel = numParam(params, "bevel", 0.6, 0.1, 1);
  const heightShift = numParam(params, "heightShift", 0, -0.2, 0.2);
  const smallStone = numParam(params, "smallStone", 0.5, 0, 1);
  const blockLum = numParam(params, "blockLum", 0.24, 0, 0.36);
  const blockHue = numParam(params, "blockHue", 0.03, 0, 0.08);
  const explicitBase = optionalBaseColor(params);
  const lithNameRaw = params.lithology;
  if (lithNameRaw !== undefined && lithNameRaw !== null && !isLithologyName(String(lithNameRaw))) {
    throw new Error(`gravel_bed 未知岩种 "${String(lithNameRaw)}"`);
  }
  const defaultLith = lithologyOf(lithNameRaw === undefined ? undefined : String(lithNameRaw));
  const assortment = parseAssortment(params, "gravel_bed") ?? [
    { lith: defaultLith, weight: 1, darken: 0 },
  ];
  const seed = st.seed;

  return (u, v) => {
    const field = masonryField("rubble", u, v, cells, seed + 3);
    const edge = field.edge;
    const entry = pickAssortment(assortment, field.cellId, seed + 555);
    const lith = entry.lith;

    const h1 = hash21(field.cellId, seed + 101);
    const h2 = hash21(field.cellId, seed + 211);
    const h3 = hash21(field.cellId, seed + 307);
    const joint = 1 - smooth01(jointWidth * 0.5, jointWidth * 1.7, edge);
    const crown = smooth01(jointWidth, 0.35, edge);

    const base = explicitBase ?? lith.baseColor;
    const lum = 1 + (h1 - 0.5) * 2 * blockLum * (lith.lumSpread / 0.1);
    const darken = 1 - entry.darken;
    const hue = (h2 - 0.5) * 2 * blockHue;

    let r = base[0] * lum * darken * (1 + hue * 1.4);
    let g = base[1] * lum * darken * (1 + hue * 0.2);
    let b = base[2] * lum * darken * (1 - hue * 1.4);

    const micro = lithMicro(lith, u, v, seed);
    const mid = tileFbm(u, v, 16, 3, seed + 9);
    const fine = tileFbm(u, v, 110, 3, seed + 15) - 0.5;
    const pebble = pSpots(u, v, Math.min(60, cells * 3), 0.55, 0.32, seed + 71) * smallStone;

    const shade = 0.7 + 0.4 * mid + 0.16 * (fine * 2);
    r = r * shade * (1 - micro.dark) + r * micro.light;
    g = g * shade * (1 - micro.dark) + g * micro.light;
    b = b * shade * (1 - micro.dark) + b * micro.light;
    r *= 1 + pebble * 0.1;
    g *= 1 + pebble * 0.1;
    b *= 1 + pebble * 0.1;

    const rough0 =
      mixN(lith.roughRange[0], lith.roughRange[1], 0.15 + 0.7 * h3) +
      (h3 - 0.5) * 0.1 +
      (mid - 0.5) * 0.14 +
      st.roughShift;
    const height =
      0.08 +
      joint * 0.05 +
      crown * (0.3 + 0.36 * bevel + heightShift + (h1 - 0.5) * 0.2 + pebble * 0.1) +
      micro.height +
      fine * 0.12;
    const rough = rough0 + micro.rough * 1.2 + joint * 0.08;
    const ao = 1 - joint * 0.65 - (1 - crown) * 0.1 - micro.dark * 0.4 - pebble * 0.05;

    return finish({ r, g, b, height, rough, ao }, st, edge, u, v);
  };
};

export const STONE_PRESETS: Readonly<Record<string, PresetFactory>> = {
  stone_masonry: stoneMasonry,
  stone_dressed: stoneDressed,
  natural_rock: naturalRock,
  gravel_bed: gravelBed,
};
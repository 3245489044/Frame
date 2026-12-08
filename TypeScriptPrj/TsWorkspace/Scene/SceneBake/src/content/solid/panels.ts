/**
 * 板件剖面化（frame 版）：任意朝向的大薄板 → 带真实起伏的挤出件。
 *
 * 与上一版的区别：不再按"薄轴是 z、长轴是 x"写死两个欧拉角，而是先解出
 * `PlateFrame`（u 面内长轴 / t 板厚朝内 / v 面内短轴），特征生成器只在 (u, v) 平面里工作。
 * 于是竖板（侧板、端墙）与卧板（顶板、地板）走同一条代码路径，只是特征不同：
 * - vertical → corrugation（瓦楞，波峰朝内，外观不外扩）
 * - top / floor → tread（浅防滑纹，只朝内，外观保持平）
 *
 * 纪律：只增不减（内核无 CSG）；同规格板成簇整簇替换；板面已有开口则不换。
 */

import type { V3 } from "scene-framework-three";
import type { BoxPart } from "./details.js";
import { centerOf, plateFrameOf, type FrameOptions, type PlateFrame } from "./frame.js";

export interface PanelOptions extends FrameOptions {
  /** 瓦楞波距上限（米）。 */
  readonly period?: number;
  readonly maxPeriods?: number;
  /** 波高上限（米）；实际取 min(wave, 板厚 × waveRatio)。 */
  readonly wave?: number;
  readonly waveRatio?: number;
  /** 单件最多替换几块板。 */
  readonly maxPanels?: number;
  /** 不参与剖面化的桶（玻璃/窗纱等透明或薄膜材质，剖面化会失真）。 */
  readonly skipBuckets?: readonly string[];
  /** 板面被碎件累计覆盖超过该比例则跳过（默认 0.06）。 */
  readonly coverage?: number;
  /** 面板化允许增加的三角上限（由配方预算反推）；超出则不再替换更小的板。 */
  readonly triBudget?: number;
}

/** 每段波纹折算的三角量级：竖板 corrugation 实测约 9 / 段，卧板 tread 约 25 / 段。 */
const TRI_PER_PERIOD_VERTICAL = 10;
const TRI_PER_PERIOD_TREAD = 26;
/** 一个被吸收的盒状肋折算的三角量级（用于净成本估算）。 */
const TRI_PER_RIB_BOX = 12;

const DEFAULT_PANEL: Required<Omit<PanelOptions, "skipBuckets" | "triBudget">> = {
  period: 0.36,
  maxPeriods: 18,
  wave: 0.045,
  waveRatio: 1.2,
  minLong: 1.4,
  minShort: 0.8,
  maxThick: 0.08,
  maxPanels: 6,
  coverage: 0.06,
};

export interface PanelPlan {
  readonly parts: Record<string, unknown>[];
  readonly panels: number;
  readonly replaced: { min: V3; max: V3 }[];
  /** 按朝向拆账，便于验证"frame 化到底吃下了哪几种朝向"。 */
  readonly byKind: { vertical: number; top: number; floor: number };
  /** 被"肋吸收"删掉的原肋索引（这些件不再出现在输出里）。 */
  readonly dropped: number[];
  /** 走肋吸收路径的板数。 */
  readonly ribAbsorbed: number;
}

/** 板上是否已有"开口/贴片"（窗、门、铭牌）：面内两轴都在 0.3 m–板面一半之间。 */
function hasOpening(part: BoxPart, others: readonly BoxPart[], thin: number, thick: number): boolean {
  const inPlane = [0, 1, 2].filter((axis) => axis !== thin);
  const a0 = inPlane[0]!;
  const a1 = inPlane[1]!;
  return others.some((other) => {
    if (other === part) return false;
    if (Math.abs(other.pos[thin]! - part.pos[thin]!) > thick / 2 + 0.06) return false;
    for (const axis of inPlane) {
      if (Math.abs(other.pos[axis]! - part.pos[axis]!) > part.size[axis]! / 2) return false;
    }
    if (other.size[a0]! < 0.3 || other.size[a1]! < 0.3) return false;
    return other.size[a0]! <= part.size[a0]! * 0.5 && other.size[a1]! <= part.size[a1]! * 0.5;
  });
}

/**
 * 板面被"碎件"占用（百叶窗格栅、竖肋、锁杆、扶手）：单件都不到 0.3 m，但累计面积可观。
 * 这类板上再叠一层瓦楞会与原有细件穿插，出现"瓦楞穿窗"。
 */
function hasSurfaceParts(part: BoxPart, others: readonly BoxPart[], thin: number, coverage: number): boolean {
  const inPlane = [0, 1, 2].filter((axis) => axis !== thin);
  const a0 = inPlane[0]!;
  const a1 = inPlane[1]!;
  const halfThin = part.size[thin]! / 2 + 0.06;
  const area = part.size[a0]! * part.size[a1]!;
  let covered = 0;
  for (const other of others) {
    if (other === part) continue;
    if (Math.abs(other.pos[thin]! - part.pos[thin]!) > halfThin) continue;
    // 只算"贴片"：与板共面且厚度与板同量级的碎件；贯穿板的角柱、横梁不算。
    if (other.size[thin]! > part.size[thin]! * 3 + 0.02) continue;
    if (Math.abs(other.pos[a0]! - part.pos[a0]!) > part.size[a0]! / 2) continue;
    if (Math.abs(other.pos[a1]! - part.pos[a1]!) > part.size[a1]! / 2) continue;
    const span0 = Math.min(other.size[a0]!, part.size[a0]!);
    const span1 = Math.min(other.size[a1]!, part.size[a1]!);
    if (span0 < 0.04 || span1 < 0.04) continue;
    covered += span0 * span1;
    if (covered >= area * coverage) return true;
  }
  return false;
}

/**
 * 肋阵列识别：板上贴着一排"跨满板面短向、面内另一向很窄"的条状件（等距 ≥4 根）。
 * 这类是配方用"18 根竖条"手工表达的瓦楞 —— 可以整簇换成一块连续瓦楞断面，
 * 视觉上是连续明暗过渡，三角还更省（18 个盒 ≈ 216，一块挤出件 ≈ 190）。
 */
function ribGroupOf(
  part: BoxPart,
  others: readonly BoxPart[],
  thin: number,
  thick: number,
): { indexes: number[]; pitch: number } | undefined {
  const inPlane = [0, 1, 2].filter((axis) => axis !== thin);
  const a0 = inPlane[0]!;
  const a1 = inPlane[1]!;
  const longAxis = part.size[a0]! >= part.size[a1]! ? a0 : a1;
  const shortAxis = longAxis === a0 ? a1 : a0;
  const shortSpan = part.size[shortAxis]!;
  const halfThin = thick / 2 + 0.06;

  // 按"阵列轴"分组：同一块板上可能既有竖排肋（沿 x 排），又有顶梁/门槛（沿 y 横跨）。
  // 只取件数最多的一组，另一组当作结构件忽略。
  const byAxis = new Map<number, { index: number; at: number }[]>();
  others.forEach((other, index) => {
    if (other === part) return;
    if (Math.abs(other.pos[thin]! - part.pos[thin]!) > halfThin) return;
    if (other.size[thin]! > thick * 3 + 0.02) return;
    for (const axis of inPlane) {
      if (Math.abs(other.pos[axis]! - part.pos[axis]!) > part.size[axis]! / 2) return;
    }
    // 肋自身：面内一个方向跨满板面短向的 80%（竖条），另一个方向不超过 0.12 m（条宽）。
    const span0 = other.size[a0]!;
    const span1 = other.size[a1]!;
    const wide = Math.max(span0, span1);
    const narrow = Math.min(span0, span1);
    if (wide < shortSpan * 0.8 || narrow > 0.12) return;
    const axis = span0 <= span1 ? a0 : a1;
    const list = byAxis.get(axis) ?? [];
    list.push({ index, at: other.pos[axis]! });
    byAxis.set(axis, list);
  });

  let best: { index: number; at: number }[] | undefined;
  for (const list of byAxis.values()) {
    if (!best || list.length > best.length) best = list;
  }
  if (!best || best.length < 5) return undefined;

  best.sort((left, right) => left.at - right.at);
  const gaps = best.slice(1).map((hit, i) => hit.at - best![i]!.at);
  const sortedGaps = [...gaps].sort((x, y) => x - y);
  const pitch = sortedGaps[Math.floor(sortedGaps.length / 2)]!;
  if (pitch < 0.08 || pitch > 0.8) return undefined;

  // 等距自校验：以某根为锚，数出落在同相位的条数（容差 15% 周期）。
  // 真实配方里常混着门框、锁杆等少量异形件，只要同相位链够长就整簇吸收。
  let chain = best;
  for (const anchor of best) {
    const aligned = best.filter((hit) => {
      const k = (hit.at - anchor.at) / pitch;
      return Math.abs(k - Math.round(k)) < 0.15;
    });
    if (aligned.length > chain.length) chain = aligned;
  }
  if (chain.length < 5) return undefined;
  if (chain.length < best.length * 0.6) return undefined;

  return { indexes: chain.map((hit) => hit.index), pitch };
}

function periodsOf(frame: PlateFrame, config: Required<Omit<PanelOptions, "skipBuckets" | "triBudget">>): number {
  const rawPeriod = frame.kind === "vertical" ? config.period : 0.22;
  return Math.min(Math.max(2, Math.round(frame.long / rawPeriod)), config.maxPeriods);
}

/** 用 frame 生成一块剖面化板。 */
function panelFromFrame(frame: PlateFrame, bucket: string, config: Required<Omit<PanelOptions, "skipBuckets" | "triBudget">>): Record<string, unknown> {
  const waveCap = frame.kind === "vertical" ? config.wave : 0.012;
  const wave = Math.min(waveCap, frame.thick * config.waveRatio);
  const periods = periodsOf(frame, config);
  const period = frame.long / periods;
  const margin = Math.min(frame.long * 0.03, frame.kind === "vertical" ? 0.06 : 0.05);

  return {
    bucket,
    op: "extrude",
    profile: {
      preset: frame.kind === "vertical" ? "corrugation" : "tread",
      length: frame.long,
      period,
      wave,
      thick: frame.thick,
      margin,
    },
    // 局部 z 沿 v 挤出、区间对称 → 板在 v 方向居中；局部 y=0 落在 origin（外表面）。
    z: [-frame.short / 2, frame.short / 2],
    rot: frame.rot,
    pos: frame.origin,
  };
}

/** 肋阵列吸收版：整簇肋换成一块连续瓦楞，波峰对齐原肋所在平面。 */
function panelFromRibs(
  frame: PlateFrame,
  bucket: string,
  config: Required<Omit<PanelOptions, "skipBuckets" | "triBudget">>,
  pitch: number,
): Record<string, unknown> {
  const wave = Math.min(0.035, frame.thick * config.waveRatio);
  const periods = Math.min(Math.max(2, Math.round(frame.long / pitch)), config.maxPeriods);
  const period = frame.long / periods;
  const margin = Math.min(pitch / 2, frame.long / 2 - 1e-3);
  // 波峰朝 +t（板内），把原点整体外移一个波高，波峰就落在原来的外表面上 —— 外观即原肋的凸起。
  const pos: V3 = [
    frame.origin[0] - frame.t[0] * wave,
    frame.origin[1] - frame.t[1] * wave,
    frame.origin[2] - frame.t[2] * wave,
  ];
  return {
    bucket,
    op: "extrude",
    profile: {
      preset: "corrugation",
      length: frame.long,
      period,
      wave,
      thick: frame.thick,
      margin,
      rise: 0.5,
      fall: 0.5,
    },
    z: [-frame.short / 2, frame.short / 2],
    rot: frame.rot,
    pos,
  };
}

export function planPanels(parts: readonly BoxPart[], options: PanelOptions = {}): PanelPlan {
  const config = { ...DEFAULT_PANEL, ...options };
  const skip = new Set(options.skipBuckets ?? []);
  const center = centerOf(parts);
  const byKind = { vertical: 0, top: 0, floor: 0 };
  const budget = Math.min(config.maxPanels, Math.max(2, Math.round(parts.length * 0.12)));

  const frames = new Map<number, PlateFrame>();
  /** 走"肋吸收"路径的板：记录要删掉的肋索引与它们的间距。 */
  const ribPlans = new Map<number, { indexes: number[]; pitch: number }>();
  const claimedRibs = new Set<number>();
  parts.forEach((part, index) => {
    if (skip.has(part.bucket)) return;
    const frame = plateFrameOf(part, center, config);
    if (!frame) return;
    const thin = part.size[0] <= part.size[1] && part.size[0] <= part.size[2] ? 0 : part.size[1] <= part.size[2] ? 1 : 2;
    const thick = part.size[thin]!;
    if (hasOpening(part, parts, thin, thick)) return;
    const busy = hasSurfaceParts(part, parts, thin, config.coverage);
    if (!busy) {
      frames.set(index, frame);
      return;
    }
    // 板面被占：先看是不是"整排等距肋"——是就能吸收成一块瓦楞，否则放弃这块板。
    const ribs = ribGroupOf(part, parts, thin, thick);
    if (!ribs) return;
    if (ribs.indexes.some((rib) => claimedRibs.has(rib))) return;
    for (const rib of ribs.indexes) claimedRibs.add(rib);
    frames.set(index, frame);
    ribPlans.set(index, ribs);
  });

  // 同规格板成簇：小屋左右墙、柜体前后板必须一起换，否则出现"一面瓦楞一面平"。
  const clusters = new Map<string, { indexes: number[]; long: number }>();
  for (const [index, frame] of frames) {
    const part = parts[index]!;
    const key = [part.bucket, part.size.map((value) => Math.round(value * 1000)).join("x")].join("|");
    const entry = clusters.get(key) ?? { indexes: [], long: frame.long };
    entry.indexes.push(index);
    clusters.set(key, entry);
  }

  const ranked = [...clusters.values()].sort((left, right) => right.long - left.long);
  const replacedIndex = new Map<number, Record<string, unknown>>();
  const replaced: { min: V3; max: V3 }[] = [];
  const dropped = new Set<number>();
  let triUsed = 0;
  for (const cluster of ranked) {
    if (replacedIndex.size >= budget) break;
    if (replacedIndex.size + cluster.indexes.length > budget) continue;
    // 三角守门：每块面板的波纹段数折算成本，超预算就跳过这一簇（更大的板已先入选）。
    // 肋吸收版把整簇肋删掉，净成本 = 面板 − 被删的肋（常常为负，不该被预算挡）。
    if (options.triBudget !== undefined) {
      const first = frames.get(cluster.indexes[0]!)!;
      const ribs = ribPlans.get(cluster.indexes[0]!);
      const unit = first.kind === "vertical" ? TRI_PER_PERIOD_VERTICAL : TRI_PER_PERIOD_TREAD;
      const periods = ribs ? Math.round(first.long / ribs.pitch) : periodsOf(first, config);
      const gross = periods * unit * cluster.indexes.length;
      const saved = ribs ? ribs.indexes.length * TRI_PER_RIB_BOX : 0;
      const cost = gross - saved;
      if (cost > 0 && triUsed + cost > options.triBudget) continue;
      triUsed += Math.max(0, cost);
    }
    for (const index of cluster.indexes) {
      const part = parts[index]!;
      const frame = frames.get(index)!;
      const ribs = ribPlans.get(index);
      replacedIndex.set(index, ribs ? panelFromRibs(frame, part.bucket, config, ribs.pitch) : panelFromFrame(frame, part.bucket, config));
      if (ribs) for (const rib of ribs.indexes) dropped.add(rib);
      byKind[frame.kind]++;
      const half: V3 = [part.size[0]! / 2, part.size[1]! / 2, part.size[2]! / 2];
      replaced.push({
        min: [part.pos[0]! - half[0], part.pos[1]! - half[1], part.pos[2]! - half[2]],
        max: [part.pos[0]! + half[0], part.pos[1]! + half[1], part.pos[2]! + half[2]],
      });
    }
  }

  const out: Record<string, unknown>[] = [];
  parts.forEach((part, index) => {
    if (dropped.has(index)) return;
    const panel = replacedIndex.get(index);
    out.push(panel ?? ({ ...part } as unknown as Record<string, unknown>));
  });
  return { parts: out, panels: replacedIndex.size, replaced, byKind, dropped: [...dropped], ribAbsorbed: ribPlans.size };
}

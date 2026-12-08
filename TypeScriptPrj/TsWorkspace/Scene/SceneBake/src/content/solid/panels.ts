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
}

const DEFAULT_PANEL: Required<PanelOptions> = {
  period: 0.36,
  maxPeriods: 18,
  wave: 0.045,
  waveRatio: 1.2,
  minLong: 1.4,
  minShort: 0.8,
  maxThick: 0.08,
  maxPanels: 6,
};

export interface PanelPlan {
  readonly parts: Record<string, unknown>[];
  readonly panels: number;
  readonly replaced: { min: V3; max: V3 }[];
  /** 按朝向拆账，便于验证"frame 化到底吃下了哪几种朝向"。 */
  readonly byKind: { vertical: number; top: number; floor: number };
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

/** 用 frame 生成一块剖面化板。 */
function panelFromFrame(frame: PlateFrame, bucket: string, config: Required<PanelOptions>): Record<string, unknown> {
  const waveCap = frame.kind === "vertical" ? config.wave : 0.012;
  const wave = Math.min(waveCap, frame.thick * config.waveRatio);
  const rawPeriod = frame.kind === "vertical" ? config.period : 0.22;
  const periods = Math.min(Math.max(2, Math.round(frame.long / rawPeriod)), config.maxPeriods);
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

export function planPanels(parts: readonly BoxPart[], options: PanelOptions = {}): PanelPlan {
  const config = { ...DEFAULT_PANEL, ...options };
  const center = centerOf(parts);
  const byKind = { vertical: 0, top: 0, floor: 0 };
  const budget = Math.min(config.maxPanels, Math.max(2, Math.round(parts.length * 0.12)));

  const frames = new Map<number, PlateFrame>();
  parts.forEach((part, index) => {
    const frame = plateFrameOf(part, center, config);
    if (!frame) return;
    const thin = part.size[0] <= part.size[1] && part.size[0] <= part.size[2] ? 0 : part.size[1] <= part.size[2] ? 1 : 2;
    if (hasOpening(part, parts, thin, part.size[thin]!)) return;
    frames.set(index, frame);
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
  for (const cluster of ranked) {
    if (replacedIndex.size >= budget) break;
    if (replacedIndex.size + cluster.indexes.length > budget) continue;
    for (const index of cluster.indexes) {
      const part = parts[index]!;
      const frame = frames.get(index)!;
      replacedIndex.set(index, panelFromFrame(frame, part.bucket, config));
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
    const panel = replacedIndex.get(index);
    out.push(panel ?? ({ ...part } as unknown as Record<string, unknown>));
  });
  return { parts: out, panels: replacedIndex.size, replaced, byKind };
}

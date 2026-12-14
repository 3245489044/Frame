/**
 * 立面局部几何：矩形相交、排布间距、件占地矩形、底高与镜像。
 * 纯函数，零随机、零 THREE。
 */

import { EPS } from "./types.js";
import type {
  Candidate,
  FacadeBand,
  FacadePieceRule,
  Rect,
} from "./types.js";

/** 两局部矩形是否相交（不含贴边）。 */
export const intersects = (a: Rect, b: Rect): boolean =>
  a.s0 < b.s1 && a.s1 > b.s0 && a.y0 < b.y1 && a.y1 > b.y0;

/**
 * 排布间距检测。竖带（band）不同的件分属上下层，交接由出挑深度分层、不由排布间距解决：
 * 只校验 s 向不贴边；同带两件才保留双向（s + y）避让，避免同一层皮叠件。
 */
export const tooClose = (a: Rect, b: Rect, gap: number, sameBand: boolean): boolean => {
  const sOverlap = a.s0 < b.s1 + gap && a.s1 > b.s0 - gap;
  if (!sameBand) return sOverlap;
  return sOverlap && a.y0 < b.y1 + gap * 0.5 && a.y1 > b.y0 - gap * 0.5;
};

/** 由规则与落点算件占地矩形（立面局部 s-y）。 */
export const rectOf = (rule: FacadePieceRule, s: number, y: number): Rect => ({
  s0: s - rule.width / 2,
  s1: s + rule.width / 2,
  y0: y,
  y1: y + rule.height,
});

/** 件底高度：贴上沿减内缩，或贴带底加内缩。 */
export const yOf = (rule: FacadePieceRule, band: FacadeBand): number => {
  const inset = rule.inset ?? 0.05;
  return rule.alignY === 'top' ? band.y1 - rule.height - inset : band.y0 + inset;
};

/** 关于门轴镜像候选；门轴未给、或镜像位与原位重合时返回 null。 */
export function mirrorCandidate(
  candidate: Candidate,
  doorS: number | null | undefined,
): Candidate | null {
  if (doorS === null || doorS === undefined) return null;
  const s = 2 * doorS - candidate.s;
  if (Math.abs(s - candidate.s) < EPS) return null;
  return { ...candidate, s };
}

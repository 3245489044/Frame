/**
 * 锚类型候选生成：位置由带 / 开间 / 洞口推，宽度只影响窗侧锚的让位量。
 * 纯生成器，不做互斥、不落位、不消费随机。
 */

import { EPS } from "./types.js";
import type {
  AnchorContext,
  Candidate,
  FacadeBand,
  FacadePieceRule,
} from "./types.js";

/** 按规则允许的锚逐个产出候选候选点。 */
export function* candidatesFor(
  rule: FacadePieceRule,
  band: FacadeBand,
  ctx: AnchorContext,
): Generator<Candidate> {
  const y = rule.alignY === 'top' ? band.y1 - rule.height - (rule.inset ?? 0.05) : band.y0 + (rule.inset ?? 0.05);

  for (const anchor of rule.anchors) {
    if (anchor === 'bayCenter' || anchor === 'roofEdge' || anchor === 'parapetFace') {
      for (let i = 0; i < ctx.bays; i++) {
        const kind = ctx.baysKinds?.[i];
        if (kind && kind !== 'solid') continue;
        yield { rule, band, s: -ctx.halfL + (i + 0.5) * ctx.moduleWidth, y, weight: rule.weight ?? 1 };
      }
      continue;
    }
    if (anchor === 'bayEdge') {
      for (let i = 1; i < ctx.bays; i++) {
        yield { rule, band, s: -ctx.halfL + i * ctx.moduleWidth, y, weight: rule.weight ?? 1 };
      }
      continue;
    }
    if (anchor === 'runEnd') {
      const endY = band.y0 + (rule.inset ?? 0.05);
      yield { rule, band, s: -ctx.halfL, y: endY, weight: rule.weight ?? 1 };
      yield { rule, band, s: ctx.halfL, y: endY, weight: rule.weight ?? 1 };
      continue;
    }
    if (anchor === 'doorHead') {
      const doorS = ctx.doorS;
      if (doorS === null || doorS === undefined) continue;
      const door = ctx.openings.find((opening) => opening.y0 <= EPS && doorS >= opening.s0 - EPS && doorS <= opening.s1 + EPS);
      if (!door) continue;
      const head = door.y1 + ctx.clearance + 0.05;
      yield { rule, band, s: doorS, y: Math.max(head, band.y0 + (rule.inset ?? 0.05)), weight: rule.weight ?? 1 };
      continue;
    }
    if (anchor === 'windowJamb') {
      const offset = rule.width / 2 + ctx.clearance + 0.02;
      for (const opening of ctx.openings) {
        if (opening.y0 <= EPS) continue;
        yield { rule, band, s: opening.s0 - offset, y, weight: rule.weight ?? 1 };
        yield { rule, band, s: opening.s1 + offset, y, weight: rule.weight ?? 1 };
      }
    }
  }
}

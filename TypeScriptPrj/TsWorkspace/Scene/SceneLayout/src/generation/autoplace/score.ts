/**
 * 座位评分与排序：按亲和类型、成组锚点、互斥/禁区约束给候选座位打分并降序。
 * 纯评分逻辑，不生成坐标、不做抽样。
 */
import { insideRoom, boxesOverlap, circleHitsBox } from "./geometry.js";
import type { AutoKeepOut, Box, GroupState, PlacedBox, Seat } from "./types.js";
import type { LayoutRoom } from "../../plan.js";
import type { NormalizedAssetSpec, PropAffinity } from "../../assignment/assets.js";
import type { SlotRole } from "../../assignment/archetype.js";
import type { SpatialMetrics } from "../../geo/spatial.js";

export interface ScoreContext {
  readonly room: LayoutRoom;
  readonly affinity: PropAffinity;
  readonly asset: NormalizedAssetSpec;
  readonly center: { x: number; z: number };
  /** 已落位实体掩体桶；实体件只与实体互斥。 */
  readonly placedSolid: readonly PlacedBox[];
  /** 已落位可穿行装饰桶；装饰件只与装饰互斥（实体已在实体桶排除）。 */
  readonly placedDecor: readonly PlacedBox[];
  readonly doorZones: readonly Box[];
  readonly keepOut: readonly AutoKeepOut[];
  readonly groupState?: GroupState;
  readonly spatial: SpatialMetrics;
  /** 槽位角色分区：配套/点缀件向同组宿主主角聚集，缺省不限。 */
  readonly slotRole?: SlotRole;
}

export function rankSeats(seats: readonly Seat[], context: ScoreContext): Seat[] {
  const scored: Array<{ seat: Seat; score: number }> = [];
  for (const seat of seats) {
    const score = scoreSeat(seat, context);
    if (score === -Infinity) continue;
    scored.push({ seat, score });
  }
  scored.sort((a, b) => b.score - a.score);
  return scored.map((entry) => entry.seat);
}

function scoreSeat(seat: Seat, context: ScoreContext): number {
  const box: Box = { minX: seat.x - seat.ex, minZ: seat.z - seat.ez, maxX: seat.x + seat.ex, maxZ: seat.z + seat.ez };
  if (!insideRoom(box, context.room, context.asset.clearance)) return -Infinity;
  const decor = !context.asset.solid;
  // 装饰件之间允许轻微贴叠；装饰件仍不得压到实体掩体上。
  // 实体掩体只与其他实体掩体做占地互斥：可穿行装饰不占碰撞空间，不能把掩体挤没。
  const gap = decor ? context.spatial.decorGap : context.spatial.itemGap;
  const others = decor ? context.placedDecor : context.placedSolid;
  for (const other of others) {
    const otherGap = other.solid ? context.spatial.itemGap : gap;
    if (boxesOverlap(box, other, otherGap)) return -Infinity;
  }
  if (context.doorZones.some((zone) => boxesOverlap(box, zone, 0.05))) return -Infinity;
  if (context.keepOut.some((circle) => circleHitsBox(circle, box))) return -Infinity;

  let score = seat.jitter;
  switch (context.affinity) {
    case "wall": {
      const nearCorner = cornerDistance(seat, context.room) < 4 ? 0.35 : 0;
      score += 1.0 + nearCorner + alignedBonus(seat, box, context.room);
      break;
    }
    case "corner":
      score += 1.2;
      break;
    case "center":
      score += 1.0 - Math.hypot(seat.x - context.center.x, seat.z - context.center.z) * 0.05;
      break;
    case "line": {
      const anchor = context.groupState;
      if (anchor) {
        const perp = anchor.axis === "x" ? seat.z : seat.x;
        score += 1.2 - Math.abs(perp - anchor.offset) * 0.4;
      } else {
        score += 1.0;
      }
      break;
    }
    case "cluster": {
      const anchor = context.groupState;
      if (anchor) {
        const distance = Math.hypot(seat.x - anchor.x, seat.z - anchor.z);
        const spread = context.asset.cluster?.spread ?? 3.2;
        if (distance > spread * 1.8) return -Infinity;
        score += 1.2 - distance * 0.15;
      } else {
        score += 1.0;
      }
      break;
    }
    default: {
      const nearest = nearestDistance(seat, decor ? context.placedDecor : context.placedSolid);
      score += 0.5 + Math.min(4, nearest) * 0.18;
      break;
    }
  }

  // 宿主-配套成组：配套/点缀角色挂在同 group 时，向该组首个落位的主角锚点靠拢；
  // 主角位不再二次聚集（锚点本身），无同组锚点时维持原评分。
  const anchor = context.groupState;
  if (anchor && context.slotRole !== "primary") {
    const hostDistance = Math.hypot(seat.x - anchor.x, seat.z - anchor.z);
    const hostReach = context.asset.cluster?.spread ?? 3.2;
    if (hostDistance > hostReach * 1.6) return -Infinity;
    const pull = context.slotRole === "companion" ? 1.1 : 0.65;
    score += pull - hostDistance * 0.28;
  }
  return score;
}

/** 长边顺着墙放：视觉上像“靠墙摆”，比横着顶在墙中间自然。 */
function alignedBonus(seat: Seat, box: Box, room: LayoutRoom): number {
  const horizontalWall = Math.abs(box.minZ - room.min.z) < 0.6 || Math.abs(box.maxZ - room.max.z) < 0.6;
  const verticalWall = Math.abs(box.minX - room.min.x) < 0.6 || Math.abs(box.maxX - room.max.x) < 0.6;
  if (horizontalWall && seat.ex > seat.ez) return 0.25;
  if (verticalWall && seat.ez > seat.ex) return 0.25;
  return 0;
}

function cornerDistance(seat: Seat, room: LayoutRoom): number {
  const xs = [room.min.x, room.max.x];
  const zs = [room.min.z, room.max.z];
  let best = Infinity;
  for (const x of xs) for (const z of zs) best = Math.min(best, Math.hypot(seat.x - x, seat.z - z));
  return best;
}

function nearestDistance(seat: Seat, placed: readonly PlacedBox[]): number {
  let best = Infinity;
  for (const box of placed) {
    const dx = Math.max(box.minX - seat.x, 0, seat.x - box.maxX);
    const dz = Math.max(box.minZ - seat.z, 0, seat.z - box.maxZ);
    best = Math.min(best, Math.hypot(dx, dz));
  }
  return best === Infinity ? 4 : best;
}

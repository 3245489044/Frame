/**
 * 组语式布局纯函数：按关系选语式、按锚位找位置。
 *
 * 只依赖 `layout.ts` 的候选位几何与 `FreeCheck` 判定；不认门、不认预算、不读随机流。
 * 落件与预算门禁在编排入口。
 */

import { isQuarterTurn } from '../math/yaw.js';
import type { RoomRect } from './layout.js';
import type { FreeCheck, Size2, Slot } from './layout.js';
import {
  centerCluster,
  facingSlots,
  facingUnit,
  ringSlots,
  shuffledSides,
  sidesByLength,
  wallRun,
} from './layout.js';

/** 组的锚位：靠墙 / 墙角 / 居中 / 门口。 */
export type PlacementAnchor = 'wall' | 'corner' | 'center' | 'door';

/** 组的关系语式：顺排 / 面对 / 围坐。 */
export type PlacementRelation = 'run' | 'facing' | 'ring';

/** 一组排好的候选位 + 实际采用的语式。 */
export interface GroupLayout {
  readonly slots: Slot[];
  readonly relation: PlacementRelation;
}

/** 主件的候选位：居中组给四个正交朝向，靠墙组给四面墙（每面再试"正面 / 转 90°"两种贴法）。 */
export function mainCandidates(
  anchor: PlacementAnchor,
  size: Size2,
  room: RoomRect,
  free: FreeCheck,
  rng: () => number,
): Slot[] {
  const out: Slot[] = [];
  const swapped = [size[1], size[0]] as const;
  if (anchor === 'center' || anchor === 'door') {
    for (const turn of [0, Math.PI / 2, Math.PI, -Math.PI / 2]) {
      const trimmed = isQuarterTurn(turn) ? swapped : size;
      const cluster = centerCluster(room, [trimmed], free);
      if (!cluster) continue;
      // 只有朝向转、位置不转：主件仍钉在同一个锚点，变的是它正面指哪。
      out.push({ rect: cluster[0]!.rect, yawLocal: cluster[0]!.yawLocal + turn });
    }
    return out;
  }
  const longOrder = sidesByLength(room);
  const sides = anchor === 'corner' ? [...longOrder.slice(2), ...longOrder.slice(0, 2)] : shuffledSides(rng);
  for (const side of sides) {
    const slots = wallRun(side, room, [size], free);
    if (slots) out.push(slots[0]!);
    if (swapped[0] !== size[0]) {
      const turned = wallRun(side, room, [swapped], free);
      if (turned) out.push(turned[0]!);
    }
  }
  return out;
}

/** `run` 语式：靠墙的组顺排，居中的组成簇。关系排不下时也退到这里。 */
function runLayout(
  anchor: PlacementAnchor,
  sizes: readonly Size2[],
  room: RoomRect,
  free: FreeCheck,
  rng: () => number,
): GroupLayout | null {
  if (anchor === 'center' || anchor === 'door') {
    const slots = centerCluster(room, sizes, free);
    return slots ? { slots, relation: 'run' } : null;
  }
  const longOrder = sidesByLength(room);
  const sides = anchor === 'corner' ? [...longOrder.slice(2), ...longOrder.slice(0, 2)] : shuffledSides(rng);
  for (const side of sides) {
    const slots = wallRun(side, room, sizes, free);
    if (slots) return { slots, relation: 'run' };
  }
  return null;
}

/**
 * 组的排法：先按**关系**选语式，再按锚位找位置。
 *
 * - `run`：沿墙顺排（靠墙锚位）或居中成簇（居中锚位）；
 * - `facing`：主件先落位，副件站在主件正前方并转向主件；第三件落到主件侧面同样转向主件；
 * - `ring`：主件居中，副件绕一圈、每件都转向主件。
 *
 * 主件落位失败就整体失败——"没有桌子的一把椅子"不是关系，是杂物。
 *
 * 返回**实际**用的语式：关系排不下时会退成顺排（两件靠墙并排仍是"一组"，不是两件散货），
 * 这时 `relation` 必须是 `run`，否则门禁会拿 facing 的朝向判据去量一排顺墙的柜子。
 */
export function layoutGroup(
  anchor: PlacementAnchor,
  relation: PlacementRelation,
  sizes: readonly Size2[],
  room: RoomRect,
  free: FreeCheck,
  rng: () => number,
): GroupLayout | null {
  if (sizes.length === 0) return null;
  const [mainSize, ...rest] = sizes as [Size2, ...Size2[]];

  // 只剩一件时关系不成立（"没有桌子的椅子"就是单件）：按单件落位，不再造空的一对。
  // 这一步不能省——降档到 1 件时会走到这里，拿自己给自己配一对会让进深翻倍，
  // 于是连一件都放不下，房间就空了。
  if (relation !== 'run' && rest.length === 0) {
    const single = mainCandidates(anchor, mainSize, room, free, rng)[0];
    return single ? { slots: [single], relation } : null;
  }

  // 关系件要试**多个**主件位：居中组的正面若对着门口禁区，转 90° 就成立；
  // 靠墙组若这面墙的正面被占，换一面墙就成立。只试第一个位会让"桌+椅"频繁降档成单件。
  if (relation === 'facing') {
    const pair = facingUnit(mainSize, rest[0]!);
    for (const unit of mainCandidates(anchor, pair.size, room, free, rng)) {
      const { main, sat } = facingSlots(unit, pair);
      if (!free(main.rect) || !free(sat.rect)) continue;
      const slots: Slot[] = [main, sat];
      // 第三件起绕到主件侧面（同一套"朝主件"的算法，起点错开一格，避开正前方的副件）。
      let fitted = true;
      for (let index = 1; index < rest.length; index++) {
        const extra = ringSlots(main, [rest[index]!], free, undefined, index)?.[1];
        if (!extra || !free(extra.rect)) {
          fitted = false;
          break;
        }
        slots.push(extra);
      }
      if (fitted) return { slots, relation: 'facing' };
    }
    // 面对排不下（3 m 深房间放两件再留 0.45 缝常常就出墙了）：退成顺排。
    // 仍然是"一组"——两件贴着同一面墙并排，读起来是"柜子旁边摞椅子"；
    // 直接返回 null 会让这组降档成单件，两件就散在房间对角线上了。
    return runLayout(anchor, sizes, room, free, rng);
  }

  if (relation === 'ring') {
    for (const main of mainCandidates(anchor, mainSize, room, free, rng)) {
      const ringed = ringSlots(main, rest, free);
      if (ringed) return { slots: ringed, relation: 'ring' };
    }
    return runLayout(anchor, sizes, room, free, rng);
  }

  return runLayout(anchor, sizes, room, free, rng);
}

/**
 * 楼栋聚合：按 envelope 把各层组聚成楼栋一等实体。
 *
 * 同一槽位的所有层组归一栋；包络取放置阶段的 envelope 矩形；楼梯按两端房间归属归入本栋；
 * 外壳取首层组外壳。空组（无外壳）不出楼栋实体。
 */

import type {
  LayoutCluster,
  LayoutFloorInfo,
  LayoutGroup,
  LayoutStair,
} from "../../plan.js";
import { toGridRect } from "../../geo/rooms.js";
import type { GroupEnvelope } from "../groups.js";

export function buildClusters(
  envelopes: readonly GroupEnvelope[],
  groups: readonly LayoutGroup[],
  stairs: readonly LayoutStair[],
  floors: readonly LayoutFloorInfo[],
): LayoutCluster[] {
  const clusters: LayoutCluster[] = [];
  for (const envelope of envelopes) {
    const levelGroups = groups
      .filter((group) => group.index === envelope.index)
      .sort((a, b) => (a.level ?? 0) - (b.level ?? 0));
    if (levelGroups.length === 0) continue;
    const shell = levelGroups[0].shell;
    const roomIds = levelGroups.flatMap((group) => group.spaceIds);
    const roomSet = new Set(roomIds);
    clusters.push({
      id: `building.${envelope.index}`,
      envelope: toGridRect(envelope.rect),
      levelGroups: levelGroups.map((group) => group.id),
      roomIds,
      floors,
      stairs: stairs.filter((stair) => roomSet.has(stair.a) || roomSet.has(stair.b)),
      ...(shell ? { shell } : {}),
    });
  }
  return clusters;
}

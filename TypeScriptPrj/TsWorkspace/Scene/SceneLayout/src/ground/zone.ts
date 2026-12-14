/**
 * 场地：把可玩范围、入口/撤离大门与周长设施整理成纯数据。
 *
 * 大门位置由入口/撤离房间朝外投影得到：门永远开在对应房间正对的那面墙上，
 * 这样“从大门进来就是入口房间”在数据层成立，产品不需要再猜。
 */

import type { GateSide, LayoutGate, LayoutGridInfo, LayoutRoom, LayoutZone } from "../plan.js";

export function buildZone(
  grid: LayoutGridInfo,
  entryRoom: LayoutRoom,
  exitRoom: LayoutRoom,
  entrySide: GateSide,
  exitSide: GateSide,
  gateWidth: number,
  cell: number,
): LayoutZone {
  const bounds = {
    x: grid.margin * cell,
    z: grid.margin * cell,
    w: (grid.width - 2 * grid.margin) * cell,
    d: (grid.depth - 2 * grid.margin) * cell,
  };
  const gates: LayoutGate[] = [
    gate("gate-entry", entryRoom, entrySide, gateWidth, grid, cell),
    gate("gate-exit", exitRoom, exitSide, gateWidth, grid, cell),
  ];
  return { id: "zone", bounds, gates, features: [] };
}

function gate(
  id: string,
  room: LayoutRoom,
  side: GateSide,
  width: number,
  grid: LayoutGridInfo,
  cell: number,
): LayoutGate {
  const west = grid.margin * cell;
  const east = (grid.width - grid.margin) * cell;
  const north = grid.margin * cell;
  const south = (grid.depth - grid.margin) * cell;
  switch (side) {
    case "west":
      return { id, side, center: { x: west, z: room.center.z }, width };
    case "east":
      return { id, side, center: { x: east, z: room.center.z }, width };
    case "north":
      return { id, side, center: { x: room.center.x, z: north }, width };
    case "south":
      return { id, side, center: { x: room.center.x, z: south }, width };
  }
}

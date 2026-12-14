/**
 * 门洞封堵纯谓词：点相对门轴的水平距离与避让净距判定。
 *
 * 纯函数、零随机、零 THREE；谓词本身不决定避让半径口径——`halfWidth` 由调用方的
 * 避让半径策略给出（碰撞盒最大水平半宽 / 固定占位半径），两条落位链各自保留策略。
 */
import type { LayoutDoor } from "../plan.js";

/** 点相对门轴的水平距离（米）。 */
export function doorAxisDistance(door: LayoutDoor, x: number, z: number): number {
  return Math.hypot(x - door.center.x, z - door.center.z);
}

/**
 * 点是否被门洞封堵：门半宽 + 物件避让半径 `halfWidth` + 净距 `clearance`。
 * 距离小于该阈值即视为贴门，不应落位。
 */
export function blockedByDoor(
  door: LayoutDoor,
  x: number,
  z: number,
  halfWidth: number,
  clearance: number,
): boolean {
  return doorAxisDistance(door, x, z) < door.width / 2 + halfWidth + clearance;
}

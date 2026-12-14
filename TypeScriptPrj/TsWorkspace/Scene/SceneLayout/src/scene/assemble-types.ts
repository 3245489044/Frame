/**
 * 计划 → SceneDecl 桥的类型契约与落点注册器。
 *
 * `place` 闭包把同一坐标写进矩阵与定位表；各实体族映射 helper 只负责把计划条目落成节点，
 * 不再各自持有 matrix/locs。
 */

import type { TransformDecl } from "scene-framework";

import type { LayoutAnchorKind } from "../plan.js";

/** 落点注册器：注册矩阵项与定位表，返回定位键（即节点 `loc`）。 */
export type PlaceRegistrar = (
  loc: string,
  x: number,
  y: number,
  z: number,
  yaw?: number,
) => string;

export interface LayoutSceneOptions {
  id?: string;
  version?: number;
  floorKind?: string;
  wallKind?: string;
  doorKind?: string;
  /** 锚点 kind 的映射；缺省用 playerStart / extraction / loot / spawn。 */
  anchorKinds?: Partial<Record<LayoutAnchorKind, string>>;
  includeProps?: boolean;
  includeWalls?: boolean;
  includeFloors?: boolean;
  /**
   * 是否输出**建筑结构**声明：一栋楼一个 `layout.group` 节点（并集、外壳规格、通向室外的开口），
   * 外加 `layout.gateSlot`（场地大门槽位）。默认输出——"整体是一栋建筑"该由布局层声明，
   * 而不是让每个产品自己从 layout 反推。结构节点**都不带碰撞**：壳体挡人是产品的事。
   */
  includeStructure?: boolean;
  /** 结构节点的 kind 覆盖；缺省 layout.group / layout.gateSlot。 */
  groupKind?: string;
  gateKind?: string;
}

/** 锚点语义 → 声明 kind 的缺省词表；只是占位词表，不绑定任何产品素材。 */
export const DEFAULT_ANCHOR_KINDS: Record<LayoutAnchorKind, string> = {
  entry: "playerStart",
  exit: "extraction",
  loot: "loot",
  spawn: "spawn",
};

/** 构造落点注册器：共享同一份 matrix 与 locs，调用顺序与原闭包一致。 */
export function createRegistrar(
  matrix: Record<string, TransformDecl>,
  locs: Record<string, { at: string }>,
): PlaceRegistrar {
  return (loc, x, y, z, yaw = 0) => {
    const key = `m.${loc}`;
    matrix[key] = { pos: [x, y, z], rot: [0, yaw, 0] };
    locs[loc] = { at: key };
    return loc;
  };
}

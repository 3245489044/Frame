/**
 * 桥接产物校验：在交给 SceneBake 装载前，先按布局语义做一轮结构检查。
 *
 * 这里只查「桥接层能判定的结构问题」，几何预算/互穿/覆盖率仍由 SceneBake 的 check 门禁负责。
 * 返回诊断列表；存在 severity=error 时，上层不应把配方送烘。
 */

import type { BridgeLayoutSnapshot, BridgeMapping } from "./types.js";
import type { BridgeRecipe } from "./generate.js";

/** 校验配方与快照的一致性，返回诊断。 */
export function validateBridgeRecipe(
  snapshot: BridgeLayoutSnapshot,
  mapping: BridgeMapping,
  recipe: BridgeRecipe,
): import("./types.js").BridgeDiagnostic[] {
  const diagnostics: import("./types.js").BridgeDiagnostic[] = [];
  const materialIds = new Set(mapping.materials.map((m) => m.id));

  // 材质引用必须在映射表里声明。
  for (const mat of recipe.materialLibrary ?? []) {
    if (!materialIds.has(mat.id)) {
      diagnostics.push({
        severity: "error",
        code: "bridge/material-undeclared",
        message: `材质 ${mat.id} 未在 mapping.materials 声明`,
      });
    }
  }

  // 房间至少一间；否则场景没有地台，预览会全空。
  if (snapshot.rooms.length === 0) {
    diagnostics.push({ severity: "error", code: "bridge/no-rooms", message: "布局没有任何房间" });
  }

  // 墙段长度/厚度/高度必须为正；退化墙会产出退化碰撞盒。
  for (const wall of snapshot.walls) {
    const length = wall.to - wall.from;
    if (!(length > 0.05)) {
      diagnostics.push({
        severity: "error",
        code: "bridge/wall-degenerate",
        message: `墙段 ${wall.id} 长度退化: ${length}`,
        detail: { from: wall.from, to: wall.to },
      });
    }
    if (!(wall.thickness > 0) || !(wall.height > 0)) {
      diagnostics.push({
        severity: "error",
        code: "bridge/wall-degenerate",
        message: `墙段 ${wall.id} 厚度/高度非正`,
        detail: { thickness: wall.thickness, height: wall.height },
      });
    }
  }

  // 物件尺寸必须为正；负/零尺寸会被内核判为非法参数。
  for (const prop of snapshot.props) {
    const size = prop.collider?.size;
    if (size && (size[0] <= 0 || size[1] <= 0 || size[2] <= 0)) {
      diagnostics.push({
        severity: "error",
        code: "bridge/prop-size-invalid",
        message: `物件 ${prop.id} 碰撞盒尺寸非正`,
        detail: { size },
      });
    }
  }

  // 节点数与快照对账：地板=房间、墙=墙、门=门、物件=物件。
  const floorNodes = recipe.decl.nodes.filter((n) => n.tags?.includes("floor")).length;
  const wallNodes = recipe.decl.nodes.filter((n) => n.tags?.includes("wall")).length;
  const doorNodes = recipe.decl.nodes.filter((n) => n.tags?.includes("door")).length;
  const propNodes = recipe.decl.nodes.filter((n) => n.tags?.includes("prop")).length;

  if (floorNodes !== snapshot.rooms.length) {
    diagnostics.push({
      severity: "error",
      code: "bridge/count-mismatch",
      message: `地板节点数 ${floorNodes} ≠ 房间数 ${snapshot.rooms.length}`,
    });
  }
  if (wallNodes !== snapshot.walls.length) {
    diagnostics.push({
      severity: "error",
      code: "bridge/count-mismatch",
      message: `墙节点数 ${wallNodes} ≠ 墙段数 ${snapshot.walls.length}`,
    });
  }
  if (doorNodes !== snapshot.doors.length) {
    diagnostics.push({
      severity: "error",
      code: "bridge/count-mismatch",
      message: `门节点数 ${doorNodes} ≠ 门数 ${snapshot.doors.length}`,
    });
  }
  if (propNodes !== snapshot.props.length) {
    diagnostics.push({
      severity: "error",
      code: "bridge/count-mismatch",
      message: `物件节点数 ${propNodes} ≠ 物件数 ${snapshot.props.length}`,
    });
  }

  return diagnostics;
}

/** 是否存在阻断性 error。 */
export function hasError(diagnostics: readonly import("./types.js").BridgeDiagnostic[]): boolean {
  return diagnostics.some((d) => d.severity === "error");
}

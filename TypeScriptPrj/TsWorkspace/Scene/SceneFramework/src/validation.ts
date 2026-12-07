/**
 * 声明结构校验。
 *
 * 只检查声明自身是否自洽（id、引用、父级、碰撞尺寸等）。
 * “节点 loc 是否能被 provider 反解”由 planner 在运行时判断，因为 loc 可以来自
 * 过程化 provider，不一定登记在 decl.locs 中。
 */

import { type PlacementDecl, type SceneDecl } from "./decl.js";
import { type Diagnostic, DiagnosticBag, DiagnosticCode } from "./diagnostics.js";
import { toVec3 } from "./math/vec3.js";

export function validateSceneDecl(decl: SceneDecl): Diagnostic[] {
  const bag = new DiagnosticBag();
  if (!decl || typeof decl !== "object") {
    bag.error(DiagnosticCode.SceneIdEmpty, "场景声明为空");
    return bag.toArray();
  }

  if (!decl.id || !decl.id.trim()) {
    bag.error(DiagnosticCode.SceneIdEmpty, "场景缺少 id", { path: "id" });
  }
  if (!Number.isInteger(decl.version) || decl.version < 0) {
    bag.error(DiagnosticCode.SceneVersionInvalid, `场景 version 非法: ${String(decl.version)}`, {
      path: "version",
    });
  }

  const placements = decl.placements ?? [];
  const placementIds = new Set<string>();
  for (let index = 0; index < placements.length; index++) {
    const placement = placements[index];
    const path = `placements[${index}]`;
    if (!placement.id || !placement.id.trim()) {
      bag.error(DiagnosticCode.PlacementIdEmpty, "placement 缺少 id", { path });
      continue;
    }
    if (placementIds.has(placement.id)) {
      bag.error(DiagnosticCode.DuplicatePlacementId, `placement id 重复: ${placement.id}`, {
        path,
        placementId: placement.id,
      });
      continue;
    }
    placementIds.add(placement.id);
    if (!placement.transform) {
      bag.error(DiagnosticCode.PlacementTransformMissing, `placement 缺少 transform: ${placement.id}`, {
        path: `${path}.transform`,
        placementId: placement.id,
      });
    }
  }

  for (let index = 0; index < placements.length; index++) {
    const placement = placements[index];
    if (placement.parent && !placementIds.has(placement.parent)) {
      bag.error(
        DiagnosticCode.PlacementParentMissing,
        `placement ${placement.id} 的父级不存在: ${placement.parent}`,
        {
          path: `placements[${index}].parent`,
          placementId: placement.id,
        },
      );
    }
  }

  detectPlacementCycles(placements, placementIds, bag);

  for (const [loc, locDecl] of Object.entries(decl.locs ?? {})) {
    const path = `locs.${loc}`;
    const hasAt = locDecl.at !== undefined;
    const placementRefs = locDecl.placements ?? [];
    const hasPlacements = placementRefs.length > 0;

    if (!hasAt && !hasPlacements) {
      bag.error(DiagnosticCode.LocEmpty, `loc 未声明 at 或 placements: ${loc}`, { path, loc });
    }
    if (hasAt && hasPlacements) {
      bag.error(DiagnosticCode.LocAmbiguous, `loc 同时声明 at 与 placements: ${loc}`, { path, loc });
    }
    if (typeof locDecl.at === "string" && !(decl.matrix ?? {})[locDecl.at]) {
      bag.error(DiagnosticCode.LocUnknownMatrix, `loc ${loc} 引用了不存在的 matrix: ${locDecl.at}`, {
        path: `${path}.at`,
        loc,
      });
    }
    for (const placementId of placementRefs) {
      if (!placementIds.has(placementId)) {
        bag.error(DiagnosticCode.LocUnknownPlacement, `loc ${loc} 引用了不存在的 placement: ${placementId}`, {
          path: `${path}.placements`,
          loc,
          placementId,
        });
      }
    }
  }

  const nodeIds = new Set<string>();
  const nodes = decl.nodes ?? [];
  for (let index = 0; index < nodes.length; index++) {
    const node = nodes[index];
    const path = `nodes[${index}]`;
    if (!node.id || !node.id.trim()) {
      bag.error(DiagnosticCode.NodeIdEmpty, "node 缺少 id", { path });
    } else if (nodeIds.has(node.id)) {
      bag.error(DiagnosticCode.DuplicateNodeId, `node id 重复: ${node.id}`, {
        path,
        nodeId: node.id,
      });
    } else {
      nodeIds.add(node.id);
    }
    if (!node.loc || !node.loc.trim()) {
      bag.error(DiagnosticCode.NodeLocEmpty, `node 缺少 loc: ${node.id ?? path}`, {
        path: `${path}.loc`,
        nodeId: node.id,
      });
    }
    if (!node.kind || !node.kind.trim()) {
      bag.error(DiagnosticCode.NodeKindEmpty, `node 缺少 kind: ${node.id ?? path}`, {
        path: `${path}.kind`,
        nodeId: node.id,
      });
    }
    if (node.collider) {
      const size = toVec3(node.collider.size, 0);
      if (!(size.x > 0 && size.y > 0 && size.z > 0)) {
        bag.error(
          DiagnosticCode.ColliderSizeInvalid,
          `node ${node.id} 的碰撞尺寸必须为正: [${size.x}, ${size.y}, ${size.z}]`,
          { path: `${path}.collider.size`, nodeId: node.id },
        );
      }
    }
    for (let slotIndex = 0; slotIndex < (node.slots?.length ?? 0); slotIndex++) {
      const rule = node.slots![slotIndex]!;
      const slotPath = `${path}.slots[${slotIndex}]`;
      if (!rule.slot || !rule.slot.trim()) {
        bag.error(DiagnosticCode.NodeSlotInvalid, `node ${node.id} 分槽规则缺少槽位 id`, {
          path: slotPath,
          nodeId: node.id,
        });
      }
      if (rule.normalAligned) {
        const [dir, threshold] = rule.normalAligned;
        const finiteDir = Array.isArray(dir) && dir.length === 3 && dir.every((v) => Number.isFinite(v));
        const len = finiteDir ? Math.hypot(dir[0]!, dir[1]!, dir[2]!) : 0;
        if (!finiteDir || len < 1e-12) {
          bag.error(DiagnosticCode.NodeSlotInvalid, `node ${node.id} 法线朝向方向非法`, {
            path: `${slotPath}.normalAligned`,
            nodeId: node.id,
          });
        } else if (!(Number.isFinite(threshold) && threshold >= 0 && threshold <= 1)) {
          bag.error(DiagnosticCode.NodeSlotInvalid, `node ${node.id} 法线朝向阈值须在 [0,1]`, {
            path: `${slotPath}.normalAligned`,
            nodeId: node.id,
          });
        }
      }
    }
  }

  const anchorIds = new Set<string>();
  const anchors = decl.anchors ?? [];
  for (let index = 0; index < anchors.length; index++) {
    const anchor = anchors[index];
    const path = `anchors[${index}]`;
    if (!anchor.id || !anchor.id.trim()) {
      bag.error(DiagnosticCode.AnchorIdEmpty, "anchor 缺少 id", { path });
    } else if (anchorIds.has(anchor.id)) {
      bag.error(DiagnosticCode.DuplicateAnchorId, `anchor id 重复: ${anchor.id}`, {
        path,
        anchorId: anchor.id,
      });
    } else {
      anchorIds.add(anchor.id);
    }
    if (!anchor.loc || !anchor.loc.trim()) {
      bag.error(DiagnosticCode.AnchorLocEmpty, `anchor 缺少 loc: ${anchor.id ?? path}`, {
        path: `${path}.loc`,
        anchorId: anchor.id,
      });
    }
  }

  return bag.toArray();
}

function detectPlacementCycles(
  placements: readonly PlacementDecl[],
  placementIds: ReadonlySet<string>,
  bag: DiagnosticBag,
): void {
  const byId = new Map(placements.filter((placement) => placement.id).map((placement) => [placement.id, placement] as const));
  const state = new Map<string, 1 | 2>();
  const reported = new Set<string>();

  const visit = (id: string): void => {
    const current = state.get(id);
    if (current === 1) {
      if (!reported.has(id)) {
        reported.add(id);
        bag.error(DiagnosticCode.PlacementParentCycle, `placement 父级成环: ${id}`, {
          placementId: id,
        });
      }
      return;
    }
    if (current === 2) return;

    state.set(id, 1);
    const placement = byId.get(id);
    if (placement?.parent && placementIds.has(placement.parent)) {
      visit(placement.parent);
    }
    state.set(id, 2);
  };

  for (const id of placementIds) visit(id);
}

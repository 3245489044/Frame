/**
 * ScenePlanner：SceneDecl + LocProvider → ScenePlan。
 *
 * 流程：结构校验 → 逐 loc 反解（同 loc 只解一次）→ 节点/锚点 × 落点连接 →
 * 世界 AABB 碰撞体。任何一个未命中都只产生诊断与缺失产出，不兜底、不猜坐标。
 */

import type { NodeDecl, SceneDecl } from "./decl.js";
import { type Diagnostic, DiagnosticBag, DiagnosticCode } from "./diagnostics.js";
import { DeclaredLocProvider } from "./loc/declared.js";
import type { LocContext, LocProvider, LocResolution, ResolvedPlacement } from "./loc/provider.js";
import { aabbFromBox } from "./math/aabb.js";
import { mat4TransformPoint } from "./math/mat4.js";
import { toVec3, vec3 } from "./math/vec3.js";
import type {
  ScenePlan,
  ScenePlanAnchor,
  ScenePlanCollider,
  ScenePlanObject,
} from "./plan.js";
import { validateSceneDecl } from "./validation.js";

export interface ScenePlannerOptions {
  /** 不传时使用 DeclaredLocProvider(decl)。 */
  locProvider?: LocProvider;
  context?: LocContext;
}

export class ScenePlanner {
  private readonly provider: LocProvider;
  private readonly context: LocContext;

  constructor(
    private readonly decl: SceneDecl,
    options: ScenePlannerOptions = {},
  ) {
    this.provider = options.locProvider ?? new DeclaredLocProvider(decl);
    this.context = options.context ?? {};
  }

  plan(): ScenePlan {
    const bag = new DiagnosticBag();
    bag.merge(validateSceneDecl(this.decl));

    const resolutions = new Map<string, LocResolution>();
    const resolve = (loc: string): LocResolution => {
      const cached = resolutions.get(loc);
      if (cached) return cached;
      const resolution = this.provider.resolve(loc, this.context);
      resolutions.set(loc, resolution);
      bag.merge(resolution.diagnostics);
      return resolution;
    };

    const objects: ScenePlanObject[] = [];
    const anchors: ScenePlanAnchor[] = [];
    const colliders: ScenePlanCollider[] = [];

    for (const node of this.decl.nodes ?? []) {
      const resolution = resolve(node.loc);
      if (!reportUnresolved(resolution, bag, { loc: node.loc, nodeId: node.id })) continue;

      for (const placement of resolution.placements) {
        objects.push(buildObject(node, placement));
        const collider = buildCollider(node, placement);
        if (collider) colliders.push(collider);
      }
    }

    for (const anchor of this.decl.anchors ?? []) {
      const resolution = resolve(anchor.loc);
      if (!reportUnresolved(resolution, bag, { loc: anchor.loc, anchorId: anchor.id })) continue;

      for (const placement of resolution.placements) {
        anchors.push({
          key: `${anchor.id}::${placement.id}`,
          id: anchor.id,
          kind: anchor.kind ?? "anchor",
          loc: anchor.loc,
          placementId: placement.id,
          matrix: placement.matrix,
          position: mat4TransformPoint(placement.matrix, vec3()),
          params: { ...(anchor.params ?? {}), ...placement.params },
          tags: mergeTags(anchor.tags, placement.tags),
        });
      }
    }

    return {
      sceneId: this.decl.id,
      version: this.decl.version,
      capabilities: this.decl.capabilities?.length ? [...this.decl.capabilities] : undefined,
      objects,
      anchors,
      colliders,
      diagnostics: bag.toArray(),
    };
  }
}

function buildObject(node: NodeDecl, placement: ResolvedPlacement): ScenePlanObject {
  const slots = node.slots?.length ? node.slots.map((rule) => ({ ...rule })) : undefined;
  return {
    key: `${node.id}::${placement.id}`,
    id: node.id,
    kind: node.kind,
    loc: node.loc,
    placementId: placement.id,
    matrix: placement.matrix,
    position: mat4TransformPoint(placement.matrix, vec3()),
    params: { ...(node.params ?? {}), ...placement.params },
    tags: mergeTags(node.tags, placement.tags),
    ...(slots ? { slots } : {}),
  };
}

function buildCollider(node: NodeDecl, placement: ResolvedPlacement): ScenePlanCollider | null {
  const collider = node.collider;
  if (!collider || collider.enabled === false) return null;

  const size = toVec3(collider.size, 0);
  if (!(size.x > 0 && size.y > 0 && size.z > 0)) return null;

  const offset = toVec3(collider.offset, 0);
  const box = aabbFromBox(placement.matrix, size, offset);
  return {
    nodeId: node.id,
    placementId: placement.id,
    min: box.min,
    max: box.max,
  };
}

function reportUnresolved(
  resolution: LocResolution,
  bag: DiagnosticBag,
  meta: { loc: string; nodeId?: string; anchorId?: string },
): boolean {
  if (resolution.ok && resolution.placements.length > 0) return true;

  const alreadyReported = resolution.diagnostics.some((item) => item.severity === "error");
  if (!alreadyReported) {
    const diagnostic: Diagnostic = {
      severity: "error",
      code: resolution.ok ? DiagnosticCode.PlanNoPlacements : DiagnosticCode.PlanUnknownLoc,
      message: resolution.ok
        ? `loc 没有产出任何落点: ${resolution.loc}`
        : `loc 无法反解: ${resolution.loc}`,
      loc: meta.loc,
      ...(meta.nodeId ? { nodeId: meta.nodeId } : {}),
      ...(meta.anchorId ? { anchorId: meta.anchorId } : {}),
    };
    bag.push(diagnostic);
  }
  return false;
}

function mergeTags(
  left: readonly string[] | undefined,
  right: readonly string[] | undefined,
): string[] {
  const merged: string[] = [];
  for (const tag of [...(left ?? []), ...(right ?? [])]) {
    if (!merged.includes(tag)) merged.push(tag);
  }
  return merged;
}

/** 便捷函数：一次性完成 plan。 */
export function planScene(decl: SceneDecl, options?: ScenePlannerOptions): ScenePlan {
  return new ScenePlanner(decl, options).plan();
}

/**
 * DeclaredLocProvider：从 SceneDecl 的 locs / placements / matrix 反解落点。
 *
 * 只做声明内的事：不生成过程化落点（那是 F5 的 ProceduralLocProvider）。
 * 所有父级变换显式合成，参数按 loc → placement 覆盖，节点参数由 planner 再覆盖。
 */

import { type LocDecl, type PlacementDecl, type SceneDecl, type TransformDecl } from "../decl.js";
import { type Diagnostic, DiagnosticBag, DiagnosticCode } from "../diagnostics.js";
import { type Mat4, mat4Compose, mat4Multiply } from "../math/mat4.js";
import { quatFromEuler } from "../math/quat.js";
import { toVec3 } from "../math/vec3.js";
import type { LocContext, LocProvider, LocResolution, ResolvedPlacement } from "./provider.js";

export class DeclaredLocProvider implements LocProvider {
  private readonly matrix: Readonly<Record<string, TransformDecl>>;
  private readonly locs: Readonly<Record<string, LocDecl>>;
  private readonly placements = new Map<string, PlacementDecl>();
  private readonly structuralDiagnostics: readonly Diagnostic[];

  constructor(decl: SceneDecl) {
    this.matrix = decl.matrix ?? {};
    this.locs = decl.locs ?? {};

    const bag = new DiagnosticBag();
    for (const placement of decl.placements ?? []) {
      if (!placement.id) {
        bag.error(DiagnosticCode.PlacementIdEmpty, "placement 缺少 id", {
          path: "placements",
        });
        continue;
      }
      if (this.placements.has(placement.id)) {
        bag.error(DiagnosticCode.DuplicatePlacementId, `placement id 重复: ${placement.id}`, {
          path: "placements",
          placementId: placement.id,
        });
        continue;
      }
      if (!placement.transform) {
        bag.error(
          DiagnosticCode.PlacementTransformMissing,
          `placement 缺少 transform: ${placement.id}`,
          { path: "placements", placementId: placement.id },
        );
        continue;
      }
      this.placements.set(placement.id, placement);
    }
    this.structuralDiagnostics = bag.toArray();
  }

  resolve(loc: string, _ctx: LocContext = {}): LocResolution {
    const bag = new DiagnosticBag();
    bag.merge(this.structuralDiagnostics);

    const locDecl = this.locs[loc];
    if (!locDecl) {
      bag.error(DiagnosticCode.LocUnresolved, `未声明的 loc: ${loc}`, {
        loc,
        path: `locs.${loc}`,
      });
      return { ok: false, loc, placements: [], diagnostics: bag.toArray() };
    }

    const hasAt = locDecl.at !== undefined;
    const placementIds = locDecl.placements ?? [];
    if (hasAt && placementIds.length > 0) {
      bag.error(DiagnosticCode.LocAmbiguous, `loc 同时声明了 at 与 placements: ${loc}`, {
        loc,
        path: `locs.${loc}`,
      });
      return { ok: false, loc, placements: [], diagnostics: bag.toArray() };
    }

    const placements: ResolvedPlacement[] = [];

    if (hasAt) {
      const matrix = this.resolveTransform(locDecl.at as string | TransformDecl, `locs.${loc}.at`, bag);
      if (matrix) {
        placements.push({
          id: loc,
          loc,
          matrix,
          params: { ...(locDecl.params ?? {}) },
          tags: [...(locDecl.tags ?? [])],
        });
      }
    } else {
      const seen = new Set<string>();
      for (const placementId of placementIds) {
        if (seen.has(placementId)) {
          bag.warning(
            DiagnosticCode.LocDuplicatePlacementRef,
            `loc 重复引用 placement: ${placementId}`,
            { loc, path: `locs.${loc}.placements`, placementId },
          );
          continue;
        }
        seen.add(placementId);

        const matrix = this.resolvePlacementMatrix(placementId, new Set(), bag, loc);
        const placement = this.placements.get(placementId);
        if (!matrix || !placement) continue;

        placements.push({
          id: placementId,
          loc,
          matrix,
          params: { ...(locDecl.params ?? {}), ...(placement.params ?? {}) },
          tags: [...(locDecl.tags ?? []), ...(placement.tags ?? [])],
        });
      }
    }

    if (placements.length === 0 && !bag.hasErrors) {
      bag.error(DiagnosticCode.LocNoPlacements, `loc 没有可用落点: ${loc}`, {
        loc,
        path: `locs.${loc}`,
      });
    }

    return {
      ok: placements.length > 0,
      loc,
      placements,
      diagnostics: bag.toArray(),
    };
  }

  private resolvePlacementMatrix(
    id: string,
    visiting: Set<string>,
    bag: DiagnosticBag,
    loc: string,
  ): Mat4 | null {
    if (visiting.has(id)) {
      bag.error(DiagnosticCode.PlacementParentCycle, `placement 父级成环: ${id}`, {
        loc,
        placementId: id,
      });
      return null;
    }

    const placement = this.placements.get(id);
    if (!placement) {
      bag.error(DiagnosticCode.LocUnknownPlacement, `未声明的 placement: ${id}`, {
        loc,
        placementId: id,
      });
      return null;
    }

    const local = this.transformToMatrix(placement.transform);
    if (!placement.parent) return local;

    visiting.add(id);
    const parent = this.resolvePlacementMatrix(placement.parent, visiting, bag, loc);
    visiting.delete(id);
    if (!parent) return null;

    return mat4Multiply(parent, local);
  }

  private resolveTransform(
    transform: string | TransformDecl,
    path: string,
    bag: DiagnosticBag,
  ): Mat4 | null {
    if (typeof transform === "string") {
      const named = this.matrix[transform];
      if (!named) {
        bag.error(DiagnosticCode.LocUnknownMatrix, `未声明的 matrix 坐标: ${transform}`, { path });
        return null;
      }
      return this.transformToMatrix(named);
    }
    return this.transformToMatrix(transform);
  }

  private transformToMatrix(transform: TransformDecl): Mat4 {
    return mat4Compose(
      toVec3(transform.pos, 0),
      quatFromEuler(transform.rot),
      toVec3(transform.scale, 1),
    );
  }
}

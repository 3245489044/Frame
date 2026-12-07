/**
 * 装配求解：配方 compose 段 → 落点 → ScenePlan。
 *
 * 装配模式的计划与常规模式同构（objects / anchors / colliders / diagnostics），
 * 这样 plan.json、门禁、预览、批量报告全都不需要为它开特例。
 * 差别只在语义：一个 object 代表「某零件里的某个节点，被摆到某个落点上」。
 */

import { type Diagnostic, ProceduralLocProvider, quatFromEuler, mat4Compose, mat4Multiply } from "scene-framework";
import { isAbsolute, join, resolve } from "node:path";
import { SceneBakeError } from "../errors.js";
import { exists } from "../io.js";
import { type LoadedRecipe } from "../recipe/load.js";
import type { ComposeItemDecl } from "../recipe/schema.js";
import { type PartGlb, readPartGlb, transformBounds } from "./part.js";

export interface ComposePlacement {
  readonly id: string;
  readonly matrix: readonly number[];
}

export interface ComposeResolvedItem {
  readonly decl: ComposeItemDecl;
  readonly part: PartGlb;
  readonly placements: readonly ComposePlacement[];
}

export interface ComposeAssembly {
  readonly items: readonly ComposeResolvedItem[];
  readonly diagnostics: readonly Diagnostic[];
}

/** 零件路径：相对配方文件解析；绝对路径与外部 URL 一律拒绝（自包含纪律）。 */
export function resolvePartPath(recipePath: string, model: string): string {
  if (/^[a-z]+:/i.test(model)) {
    throw new SceneBakeError("compose/part-external", `零件必须是本地路径，不能是 URL: ${model}`, { model });
  }
  const base = isAbsolute(model) ? model : join(resolve(recipePath, ".."), model);
  if (!exists(base)) {
    throw new SceneBakeError(
      "compose/part-missing",
      `零件不存在: ${base}（装配前必须先烘好这件零件）`,
      { model, resolved: base },
    );
  }
  return base;
}

function placementFromDecl(decl: ComposeItemDecl): readonly ComposePlacement[] {
  const offset = decl.offset ?? [0, 0, 0];
  const yaw = decl.yaw ?? 0;
  const scale = decl.scale ?? 1;
  const matrix = mat4Compose(
    { x: offset[0], y: offset[1], z: offset[2] },
    quatFromEuler({ x: 0, y: yaw, z: 0 }),
    { x: scale, y: scale, z: scale },
  );
  return [{ id: "static", matrix }];
}

export function resolveCompose(loaded: LoadedRecipe): ComposeAssembly {
  const compose = loaded.compose;
  if (!compose) throw new SceneBakeError("compose/missing", "配方没有 compose 段");

  const provider = new ProceduralLocProvider(loaded.rules);
  const items: ComposeResolvedItem[] = [];
  const diagnostics: Diagnostic[] = [];

  for (const decl of compose.items) {
    const part = readPartGlb(resolvePartPath(loaded.path, decl.model));

    let placements: readonly ComposePlacement[];
    if (decl.loc) {
      const resolution = provider.resolve(decl.loc, { seed: loaded.seed });
      diagnostics.push(...resolution.diagnostics);
      placements = resolution.placements.map((item) => ({ id: item.id, matrix: item.matrix }));
    } else {
      placements = placementFromDecl(decl);
    }

    items.push({ decl, part, placements });
  }

  return { items, diagnostics };
}

function matrixAt(placement: readonly number[], local: readonly number[]): readonly number[] {
  return mat4Multiply(placement, local);
}

export function planCompose(loaded: LoadedRecipe): {
  objects: {
    key: string;
    id: string;
    kind: string;
    loc: string;
    placementId: string;
    matrix: readonly number[];
    position: { x: number; y: number; z: number };
    params: Readonly<Record<string, unknown>>;
    tags: readonly string[];
  }[];
  anchors: {
    key: string;
    id: string;
    kind: string;
    loc: string;
    placementId: string;
    matrix: readonly number[];
    position: { x: number; y: number; z: number };
    params: Readonly<Record<string, unknown>>;
    tags: readonly string[];
  }[];
  colliders: { nodeId: string; placementId: string; min: { x: number; y: number; z: number }; max: { x: number; y: number; z: number } }[];
  diagnostics: readonly Diagnostic[];
} {
  const assembly = resolveCompose(loaded);
  const objects: ReturnType<typeof planCompose>["objects"] = [];
  const anchors: ReturnType<typeof planCompose>["anchors"] = [];
  const colliders: ReturnType<typeof planCompose>["colliders"] = [];

  for (const item of assembly.items) {
    const modelName = item.decl.model.replace(/\\/g, "/").split("/").pop() ?? item.decl.model;
    for (const placement of item.placements) {
      for (const node of item.part.nodes) {
        const matrix = matrixAt(placement.matrix, node.matrix);
        const key = `${node.id}::${item.decl.model}#${placement.id}`;
        objects.push({
          key,
          id: node.id,
          kind: `part:${item.part.name}`,
          loc: item.decl.loc ?? "static",
          placementId: `${modelName}#${placement.id}`,
          matrix,
          position: { x: matrix[12], y: matrix[13], z: matrix[14] },
          params: { model: modelName },
          tags: [...(item.decl.tags ?? []), ...node.tags],
        });
      }
      for (const anchor of item.part.anchors) {
        const matrix = matrixAt(placement.matrix, anchor.matrix);
        anchors.push({
          key: `${anchor.name}::${item.decl.model}#${placement.id}`,
          id: anchor.id,
          kind: anchor.kind,
          loc: item.decl.loc ?? "static",
          placementId: `${modelName}#${placement.id}`,
          matrix,
          position: { x: matrix[12], y: matrix[13], z: matrix[14] },
          params: { model: modelName },
          tags: [...(item.decl.tags ?? []), ...anchor.tags],
        });
      }
      for (const collider of item.part.colliders) {
        const bounds = transformBounds(placement.matrix, collider.min, collider.max);
        colliders.push({
          nodeId: collider.nodeId,
          placementId: `${modelName}#${placement.id}`,
          min: { x: bounds.min[0], y: bounds.min[1], z: bounds.min[2] },
          max: { x: bounds.max[0], y: bounds.max[1], z: bounds.max[2] },
        });
      }
    }
  }

  return { objects, anchors, colliders, diagnostics: assembly.diagnostics };
}

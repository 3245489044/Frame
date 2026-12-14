/**
 * 装配求解：配方 compose 段 → 落点 → 约束吸附 → ScenePlan。
 *
 * 装配模式的计划与常规模式同构（objects / anchors / colliders / diagnostics），
 * 这样聚合报告、门禁、预览、批量报告全都不需要为它开特例。
 * 差别只在语义：一个 object 代表「某零件里的某个节点，被摆到某个落点上」。
 *
 * 约束在这里一次求解完：`compose/bake` 与 `compose/plan` 都只消费 `resolveCompose`
 * 的结果，因此写进 GLB 的世界矩阵与写进计划的矩阵必然是同一份（planHash 也就覆盖了它）。
 */

import {
  mat4Compose,
  mat4Multiply,
  ProceduralLocProvider,
  quatFromEuler,
  RecipeCache,
  recipeKey,
  type Diagnostic,
} from "scene-framework";
import { isAbsolute, join, resolve } from "node:path";
import { solvePlacement, type PlacementConstraint } from "../bake/assemble/constraint.js";
import { SceneBakeError } from "../errors.js";
import { exists } from "../io.js";
import { type LoadedRecipe } from "../recipe/load.js";
import type { ComposeConstraintDecl, ComposeItemDecl } from "../recipe/schema.js";
import { type PartGlb, readPartGlb, transformBounds } from "./part.js";
import { buildPartFromDescriptor } from "./builderPart.js";
import type { PartDescriptorRegistry } from "../content/props/shared.js";
import { contentHash } from "../hash.js";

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

/** 零件缓存键版本：零件解析语义变了才升。 */
const PART_KEY_VERSION = 1;

/**
 * 零件读取缓存：键 = `recipeKey({ recipeId, version, params: { model, bindings } })`。
 *
 * bindings（模板变体参数）不改零件几何，但同一零件的两个变体是两份身份，
 * 因此各自一条缓存条目：bindings 未变命中，变了重算 —— 这正是 02-B 要求的缓存键口径。
 * 缓存只活在一次装配里，不进产物，也不拼构建机绝对路径。
 */
export class PartStore {
  private readonly cache = new RecipeCache<PartGlb>();

  load(model: string, path: string, bindings?: Readonly<Record<string, string | number | boolean>>): PartGlb {
    const key = recipeKey({
      recipeId: "scene-bake.compose.part",
      version: PART_KEY_VERSION,
      params: { model: model.replace(/\\/g, "/"), bindings: bindings ?? null, path },
    }).key;
    return this.cache.getOrSet(key, () => readPartGlb(path));
  }

  /** Builder 型零件：按 kind + params 现场构几何并桥接成 PartGlb（同进程缓存复用）。 */
  loadBuilder(
    kind: string,
    params: Readonly<Record<string, unknown>>,
    materials: LoadedRecipe["materials"],
    descriptors: PartDescriptorRegistry,
  ): PartGlb {
    const paramsKey = contentHash({ kind, params: { ...params } }).slice(0, 16);
    const key = `builder|v${PART_KEY_VERSION}|${kind}|${paramsKey}`;
    return this.cache.getOrSet(key, () =>
      buildPartFromDescriptor(kind, params, materials, descriptors.require(kind)),
    );
  }

  get size(): number {
    return this.cache.size;
  }
}

/**
 * 条目在诊断 / 别名 / 身份里的可读名：Builder 型用 kind，GLB 型用 model 文件名。
 * 两者缺一则另一来源必然存在（装载期二选一校验已保证）。
 */
export function itemName(decl: ComposeItemDecl): string {
  if (decl.kind) return decl.kind;
  const model = decl.model ?? "";
  return model.replace(/\\/g, "/").split("/").pop() ?? model;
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

function basenameOf(model: string): string {
  return model.replace(/\\/g, "/").split("/").pop() ?? model;
}

/** 锚点位置（件局部坐标）：缺省返回 undefined（求解器按件原点处理）。 */
function anchorPoint(part: PartGlb, name: string | undefined, role: string, decl: ComposeItemDecl) {
  if (name === undefined) return undefined;
  const anchor = part.anchors.find((item) => item.name === name || item.id === name);
  if (!anchor) {
    throw new SceneBakeError(
      "constraint/anchor-unknown",
      `零件 ${itemName(decl)} 没有名为 ${name} 的锚点（${role}）`,
      { model: itemName(decl), anchor: name, role, available: part.anchors.map((item) => item.name) },
    );
  }
  const matrix = anchor.matrix;
  return { x: matrix[12] as number, y: matrix[13] as number, z: matrix[14] as number };
}

function toPlacementConstraint(
  decl: ComposeItemDecl,
  self: PartGlb,
  target: PartGlb,
  constraint: ComposeConstraintDecl,
): PlacementConstraint {
  const selfPoint = anchorPoint(self, constraint.selfAnchor, "selfAnchor", decl);
  const targetPoint = anchorPoint(target, constraint.targetAnchor, "targetAnchor", decl);
  return {
    kind: constraint.kind,
    ...(constraint.axis ? { axis: constraint.axis } : {}),
    ...(constraint.targetAxis ? { targetAxis: constraint.targetAxis } : {}),
    ...(selfPoint ? { selfAnchor: selfPoint } : {}),
    ...(targetPoint ? { targetAnchor: targetPoint } : {}),
  };
}

/**
 * 落点配对：单份对单份；多份要求两边份数相同、按序号逐一对应。
 * 份数不等直接拒绝 —— 谁对谁靠猜的吸附比不吸附更坏。
 */
function solvePlacements(
  self: readonly ComposePlacement[],
  target: readonly ComposePlacement[],
  constraint: PlacementConstraint,
  decl: ComposeItemDecl,
): ComposePlacement[] {
  if (self.length !== target.length) {
    throw new SceneBakeError(
      "constraint/placement-mismatch",
      `条目 ${itemName(decl)} 与本件落点份数不一致（${self.length} vs ${target.length}），约束无法配对`,
      { model: itemName(decl), self: self.length, target: target.length },
    );
  }
  return self.map((placement, index) => ({
    id: placement.id,
    matrix: solvePlacement(placement.matrix, target[index]!.matrix, constraint),
  }));
}

/**
 * 条目别名表：`id` 优先，其次 model 与 model 文件名。
 * 同一别名命中多个条目时记为歧义，求解期显式报错（不取第一个「碰巧」的）。
 */
function buildAliasIndex(items: readonly ComposeResolvedItem[]): Map<string, number | "ambiguous"> {
  const index = new Map<string, number | "ambiguous">();
  const add = (alias: string, position: number) => {
    const existing = index.get(alias);
    if (existing === undefined) index.set(alias, position);
    else if (existing !== position) index.set(alias, "ambiguous");
  };
  items.forEach((item, position) => {
    if (item.decl.id) add(item.decl.id, position);
    add(itemName(item.decl), position);
    add(basenameOf(itemName(item.decl)), position);
  });
  return index;
}

function resolveTargetIndex(
  index: Map<string, number | "ambiguous">,
  alias: string,
  decl: ComposeItemDecl,
): number {
  const hit = index.get(alias) ?? index.get(alias.replace(/\\/g, "/"));
  if (hit === undefined) {
    throw new SceneBakeError(
      "constraint/target-unknown",
      `约束目标 ${alias} 不存在（可用条目 id 或唯一命中的 model）`,
      { model: itemName(decl), target: alias },
    );
  }
  if (hit === "ambiguous") {
    throw new SceneBakeError(
      "constraint/target-ambiguous",
      `约束目标 ${alias} 命中多个条目，请给 compose.items 加 id 区分`,
      { model: itemName(decl), target: alias },
    );
  }
  return hit;
}

/**
 * 把约束解出来并写回放置矩阵。
 *
 * 按依赖顺序求解（目标先解），带环检测：约束图必须是 DAG，否则报 `constraint/cycle`。
 */
function applyConstraints(items: ComposeResolvedItem[]): ComposeResolvedItem[] {
  const anything = items.some((item) => (item.decl.constraints?.length ?? 0) > 0);
  if (!anything) return items;

  const index = buildAliasIndex(items);
  const state = new Map<number, "solving" | "done">();
  const solved = items.slice();

  const solveItem = (position: number) => {
    const status = state.get(position);
    if (status === "done") return;
    if (status === "solving") {
      throw new SceneBakeError("constraint/cycle", "约束声明成环，无法定序求解", {
        model: itemName(solved[position]!.decl),
      });
    }
    state.set(position, "solving");

    const item = solved[position]!;
    let placements: readonly ComposePlacement[] = item.placements;
    for (const constraint of item.decl.constraints ?? []) {
      const targetPosition = resolveTargetIndex(index, constraint.target, item.decl);
      if (targetPosition === position) {
        throw new SceneBakeError("constraint/target-self", "约束目标指向自己", { model: itemName(item.decl) });
      }
      solveItem(targetPosition);
      const target = solved[targetPosition]!;
      const request = toPlacementConstraint(item.decl, item.part, target.part, constraint);
      placements = solvePlacements(placements, target.placements, request, item.decl);
    }

    solved[position] = { decl: item.decl, part: item.part, placements };
    state.set(position, "done");
  };

  for (let position = 0; position < solved.length; position++) solveItem(position);
  return solved;
}

export function resolveCompose(
  loaded: LoadedRecipe,
  store: PartStore = new PartStore(),
  descriptors?: PartDescriptorRegistry,
): ComposeAssembly {
  const compose = loaded.compose;
  if (!compose) throw new SceneBakeError("compose/missing", "配方没有 compose 段");

  const provider = new ProceduralLocProvider(loaded.rules);
  const items: ComposeResolvedItem[] = [];
  const diagnostics: Diagnostic[] = [];

  for (const decl of compose.items) {
    let part: PartGlb;
    if (decl.kind) {
      if (!descriptors) {
        throw new SceneBakeError("compose/descriptor-missing", `程序化件 ${decl.kind} 未接入描述器表`);
      }
      part = store.loadBuilder(decl.kind, decl.params ?? {}, loaded.materials, descriptors);
    } else {
      part = store.load(decl.model!, resolvePartPath(loaded.path, decl.model!), decl.bindings);
    }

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

  return { items: applyConstraints(items), diagnostics };
}

function matrixAt(placement: readonly number[], local: readonly number[]): readonly number[] {
  return mat4Multiply(placement, local);
}

/** 条目在计划/产物里的落点身份：有 id 用 id，否则沿用 model（历史配方的形态不变）。 */
export function placementTag(decl: ComposeItemDecl, modelName: string, placementId: string): string {
  return decl.id ? `${decl.id}#${placementId}` : `${modelName}#${placementId}`;
}

export function planCompose(
  loaded: LoadedRecipe,
  descriptors?: PartDescriptorRegistry,
): {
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
  colliders: {
    nodeId: string;
    placementId: string;
    min: { x: number; y: number; z: number };
    max: { x: number; y: number; z: number };
  }[];
  diagnostics: readonly Diagnostic[];
} {
  const assembly = resolveCompose(loaded, undefined, descriptors);
  const objects: ReturnType<typeof planCompose>["objects"] = [];
  const anchors: ReturnType<typeof planCompose>["anchors"] = [];
  const colliders: ReturnType<typeof planCompose>["colliders"] = [];

  for (const item of assembly.items) {
    const modelName = itemName(item.decl);
    // 变体参数进计划身份：bindings 变化必须换 planHash（否则两个变体共享缓存产物）。
    const params: Record<string, unknown> = { model: modelName };
    if (item.decl.bindings) params["bindings"] = { ...item.decl.bindings };

    for (const placement of item.placements) {
      const placementId = placementTag(item.decl, modelName, placement.id);
      for (const node of item.part.nodes) {
        const matrix = matrixAt(placement.matrix, node.matrix);
        // 同件多节点可能复用同一 `id`（源 GLB 退化兜底），身份键并入局部序号，保证 (node × placement) 维度唯一。
        const key = `${node.id}#${node.localIndex}::${item.decl.id ?? modelName}#${placement.id}`;
        objects.push({
          key,
          id: node.id,
          kind: `part:${item.part.name}`,
          loc: item.decl.loc ?? "static",
          placementId,
          matrix,
          position: { x: matrix[12], y: matrix[13], z: matrix[14] },
          params,
          tags: [...(item.decl.tags ?? []), ...node.tags],
        });
      }
      for (const anchor of item.part.anchors) {
        const matrix = matrixAt(placement.matrix, anchor.matrix);
        anchors.push({
          key: `${anchor.name}::${item.decl.id ?? modelName}#${placement.id}`,
          id: anchor.id,
          kind: anchor.kind,
          loc: item.decl.loc ?? "static",
          placementId,
          matrix,
          position: { x: matrix[12], y: matrix[13], z: matrix[14] },
          params,
          tags: [...(item.decl.tags ?? []), ...anchor.tags],
        });
      }
      for (const collider of item.part.colliders) {
        const bounds = transformBounds(placement.matrix, collider.min, collider.max);
        colliders.push({
          nodeId: collider.nodeId,
          placementId,
          min: { x: bounds.min[0], y: bounds.min[1], z: bounds.min[2] },
          max: { x: bounds.max[0], y: bounds.max[1], z: bounds.max[2] },
        });
      }
    }
  }

  return { objects, anchors, colliders, diagnostics: assembly.diagnostics };
}

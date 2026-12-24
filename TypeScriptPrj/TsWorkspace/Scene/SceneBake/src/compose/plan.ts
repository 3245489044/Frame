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
  mat4Identity,
  mat4Multiply,
  parseAssetId,
  ProceduralLocProvider,
  quatFromEuler,
  RecipeCache,
  recipeKey,
  type Diagnostic,
} from "scene-framework";
import { isAbsolute, join, resolve } from "node:path";
import { solvePlacement, type PlacementConstraint } from "../bake/assemble/constraint.js";
import { SceneBakeError, isSceneBakeError } from "../errors.js";
import { exists } from "../io.js";
import { type LoadedRecipe } from "../recipe/load.js";
import type { ComposeConstraintDecl, ComposeItemDecl, ComposeXrefDecl, Vec3Tuple } from "../recipe/schema.js";
import { type PartGlb, readPartGlb, transformBounds } from "./part.js";
import { buildPartFromDescriptor } from "./builderPart.js";
import type { PartDescriptorRegistry } from "../content/props/shared.js";
import { contentHash } from "../hash.js";

export interface ComposePlacement {
  readonly id: string;
  readonly matrix: readonly number[];
}

/** xref 解析结果（B1-3）：进计划 params、报告与诊断，也是「过期检测」的唯一读数。 */
export interface ComposeXrefStatus {
  readonly asset: string;
  /** 声明里的内容锁（规范化 64 位 hex；未声明 = null）。 */
  readonly lockedHash: string | null;
  /** 零件实际内容 sha256（代理占位时为 null）。 */
  readonly actualHash: string | null;
  /** locked = 锁与实体一致；follow = 无锁或 follow 模式接受实际值；proxy = 代理占位未读实体。 */
  readonly state: "locked" | "follow" | "proxy";
  readonly proxyUsed: boolean;
}

export interface ComposeResolveOptions {
  /** 计划/预览用（B1-3）：对声明 `xref.proxy` 的条目产出占位节点、不读实体 GLB（缺省 false，存量行为不变）。 */
  readonly proxy?: boolean;
}

export interface ComposeResolvedItem {
  readonly decl: ComposeItemDecl;
  readonly part: PartGlb;
  readonly placements: readonly ComposePlacement[];
  /** 仅声明了 `xref` 的条目带。 */
  readonly xref?: ComposeXrefStatus;
}

export interface ComposeAssembly {
  readonly items: readonly ComposeResolvedItem[];
  readonly diagnostics: readonly Diagnostic[];
  /** 所有声明了 xref 的条目的解析状态（按条目顺序）。 */
  readonly xrefs: readonly ComposeXrefStatus[];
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

function localTransformMatrix(offset: Vec3Tuple, yaw: number, scale: number): readonly number[] {
  return mat4Compose(
    { x: offset[0], y: offset[1], z: offset[2] },
    quatFromEuler({ x: 0, y: yaw, z: 0 }),
    { x: scale, y: scale, z: scale },
  );
}

/**
 * 覆盖集 `overrides.transform` 的落点语义（B1-3）：
 * - 无 `loc`（单份落点）：`offset / yaw / scale` 逐字段覆盖 decl 同名字段；
 * - 有 `loc`（loc 规则多份落点）：作为本地增量矩阵，对每个落点矩阵后乘（绕零件原点偏移 / 偏航 / 缩放）。
 * 不写 `overrides.transform` 原样返回（逐位零漂移）。
 */
function applyTransformOverride(
  decl: ComposeItemDecl,
  placements: readonly ComposePlacement[],
): readonly ComposePlacement[] {
  const transform = decl.overrides?.transform;
  if (!transform) return placements;
  if (!decl.loc) {
    const offset = transform.offset ?? decl.offset ?? [0, 0, 0];
    const yaw = transform.yaw ?? decl.yaw ?? 0;
    const scale = transform.scale ?? decl.scale ?? 1;
    return [{ id: placements[0]?.id ?? "static", matrix: localTransformMatrix(offset, yaw, scale) }];
  }
  const local = localTransformMatrix(transform.offset ?? [0, 0, 0], transform.yaw ?? 0, transform.scale ?? 1);
  return placements.map((placement) => ({ id: placement.id, matrix: mat4Multiply(placement.matrix, local) }));
}

/** 规范化 xref 锁：去 `sha256:` 前缀、小写（声明期已校验格式）。 */
export function normalizeXrefHash(hash: string): string {
  return hash.replace(/^sha256:/i, "").toLowerCase();
}

/**
 * xref 锁校验（B1-3）：
 * - 有锁且与实体实际 sha256 一致 → `locked`；
 * - 有锁但不一致：`update:"follow"` 接受并记为 `follow`；否则（缺省 locked）抛 `xref/stale`；
 * - 无锁（首次引用 = follow 语义）→ 记实际值为 `follow`，写不写锁由调用方决定。
 */
function resolveXrefStatus(decl: ComposeItemDecl, xref: ComposeXrefDecl, actualHash: string): ComposeXrefStatus {
  const parsed = parseAssetId(xref.asset);
  if (!parsed || parsed.version === undefined) {
    throw new SceneBakeError("xref/version-mismatch", `xref.asset 必须形如 ns/name@version，实际 ${xref.asset}`, {
      asset: xref.asset,
      model: itemName(decl),
    });
  }
  const lockedHash = xref.hash === undefined ? null : normalizeXrefHash(xref.hash);
  const actual = actualHash.toLowerCase();
  if (lockedHash === null) {
    return { asset: xref.asset, lockedHash: null, actualHash: actual, state: "follow", proxyUsed: false };
  }
  if (lockedHash === actual) {
    return { asset: xref.asset, lockedHash, actualHash: actual, state: "locked", proxyUsed: false };
  }
  if (xref.update === "follow") {
    return { asset: xref.asset, lockedHash, actualHash: actual, state: "follow", proxyUsed: false };
  }
  throw new SceneBakeError(
    "xref/stale",
    `外部引用 ${xref.asset}（${itemName(decl)}）已过期：锁 ${lockedHash.slice(0, 12)}… ≠ 实体 ${actual.slice(0, 12)}…（重烘被引零件后请更新 xref.hash，或改 update:"follow"）`,
    { asset: xref.asset, lockedHash, actualHash: actual, model: itemName(decl) },
  );
}

/**
 * 代理占位零件（B1-3）：计划/预览代理模式用，不读实体 GLB。
 * 只产出一个以资产名为 id 的占位节点（零矩阵），材质 / 网格 / 锚点 / 碰撞体为空。
 */
function proxyPart(decl: ComposeItemDecl, xref: ComposeXrefDecl): PartGlb {
  const id = decl.id ?? xref.asset;
  return {
    path: "",
    sha256: "",
    name: xref.asset,
    materials: [],
    meshes: [],
    nodes: [
      {
        name: id,
        id,
        kind: "proxy",
        loc: "static",
        matrix: mat4Identity(),
        meshIndex: 0,
        tags: ["xref:proxy"],
        materialId: "",
        localIndex: 0,
      },
    ],
    anchors: [],
    colliders: [],
    triangleCount: 0,
  };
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

    solved[position] = { ...item, placements };
    state.set(position, "done");
  };

  for (let position = 0; position < solved.length; position++) solveItem(position);
  return solved;
}

export function resolveCompose(
  loaded: LoadedRecipe,
  store: PartStore = new PartStore(),
  descriptors?: PartDescriptorRegistry,
  options: ComposeResolveOptions = {},
): ComposeAssembly {
  const compose = loaded.compose;
  if (!compose) throw new SceneBakeError("compose/missing", "配方没有 compose 段");

  const provider = new ProceduralLocProvider(loaded.rules);
  const items: ComposeResolvedItem[] = [];
  const diagnostics: Diagnostic[] = [];
  const xrefs: ComposeXrefStatus[] = [];

  for (const decl of compose.items) {
    // overrides.enabled=false：声明保留、条目跳过（不读零件、不进计划/产物）。
    if (decl.overrides?.enabled === false) continue;
    let part: PartGlb;
    let xrefStatus: ComposeXrefStatus | undefined;
    if (decl.kind) {
      if (!descriptors) {
        throw new SceneBakeError("compose/descriptor-missing", `程序化件 ${decl.kind} 未接入描述器表`);
      }
      part = store.loadBuilder(decl.kind, decl.params ?? {}, loaded.materials, descriptors);
    } else {
      const model = decl.model!;
      const xref = decl.xref;
      const proxyDeclared = xref?.proxy !== undefined;
      if (xref && proxyDeclared && options.proxy === true) {
        // 计划/预览代理模式：不读实体 GLB，只给占位节点。
        part = proxyPart(decl, xref);
        xrefStatus = {
          asset: xref.asset,
          lockedHash: xref.hash === undefined ? null : normalizeXrefHash(xref.hash),
          actualHash: null,
          state: "proxy",
          proxyUsed: true,
        };
      } else {
        let partPath: string;
        try {
          partPath = resolvePartPath(loaded.path, model);
        } catch (error) {
          if (isSceneBakeError(error) && error.code === "compose/part-missing" && xref) {
            if (proxyDeclared) {
              throw new SceneBakeError(
                "xref/proxy-unresolved",
                `外部引用 ${xref.asset} 声明了 proxy，但实体零件缺失（${model}）：烘焙/实体模式必须解析到实体 GLB`,
                { asset: xref.asset, model },
              );
            }
            throw new SceneBakeError("xref/missing", `外部引用 ${xref.asset} 的零件不存在: ${model}`, {
              asset: xref.asset,
              model,
            });
          }
          throw error;
        }
        part = store.load(model, partPath, decl.bindings);
        if (xref) xrefStatus = resolveXrefStatus(decl, xref, part.sha256);
      }
    }
    if (xrefStatus) xrefs.push(xrefStatus);

    let placements: readonly ComposePlacement[];
    if (decl.loc) {
      const resolution = provider.resolve(decl.loc, { seed: loaded.seed });
      diagnostics.push(...resolution.diagnostics);
      placements = resolution.placements.map((item) => ({ id: item.id, matrix: item.matrix }));
    } else {
      placements = placementFromDecl(decl);
    }
    placements = applyTransformOverride(decl, placements);

    items.push({ decl, part, placements, ...(xrefStatus ? { xref: xrefStatus } : {}) });
  }

  return { items: applyConstraints(items), diagnostics, xrefs };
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
  options: ComposeResolveOptions = {},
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
  xrefs: readonly ComposeXrefStatus[];
} {
  const assembly = resolveCompose(loaded, undefined, descriptors, options);
  const objects: ReturnType<typeof planCompose>["objects"] = [];
  const anchors: ReturnType<typeof planCompose>["anchors"] = [];
  const colliders: ReturnType<typeof planCompose>["colliders"] = [];

  for (const item of assembly.items) {
    const modelName = itemName(item.decl);
    // 变体参数进计划身份：bindings 变化必须换 planHash（否则两个变体共享缓存产物）。
    const params: Record<string, unknown> = { model: modelName };
    if (item.decl.bindings) params["bindings"] = { ...item.decl.bindings };
    // B1-3：覆盖集与外部引用解析结果进计划身份（改 overrides / 被引零件变了 → planHash 必变）。
    if (item.decl.overrides) params["overrides"] = item.decl.overrides;
    if (item.xref) {
      params["xref"] = {
        asset: item.xref.asset,
        hash: item.xref.actualHash ?? item.xref.lockedHash,
        state: item.xref.state,
        proxyUsed: item.xref.proxyUsed,
      };
    }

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

  return { objects, anchors, colliders, diagnostics: assembly.diagnostics, xrefs: assembly.xrefs };
}

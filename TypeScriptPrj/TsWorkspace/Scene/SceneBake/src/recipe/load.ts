/**
 * 配方装载：读 JSON → 结构校验 → 注入默认材质 → 绑定 loc 规则 → 合并预算 → 算哈希。
 *
 * 装载只做「把声明变成可执行对象」，不产出 ScenePlan（那是 plan 节点的事）。
 */

import type { Diagnostic, LocContext, ProceduralLocRule, SceneDecl } from "scene-framework";
import { IrGraph, evaluateGraph, parseAssetId, validateSceneDecl } from "scene-framework";
import type { DependencyRef } from "scene-framework";
import {
  recipeDependencyIndex,
  recipeGraphCache,
  summarizeRecipeGraph,
  type RecipeGraphSummary,
} from "../ir/recipeGraph.js";
import { SceneBakeError } from "../errors.js";
import { contentHash, sha256Hex } from "../hash.js";
import { readJson } from "../io.js";
import { resolve, dirname, basename } from "node:path";
import { type ResolvedBudget, type ResolvedSurface, type SurfaceLayerDecl, mergeBudget, resolveSurface } from "./budget.js";
import { type CustomLocRegistry, type LocRuleIssue, bindLocRules, validateLocRules } from "./locRules.js";
import { DEFAULT_MATERIAL, type ResolvedMaterials, resolveMaterials } from "./materials.js";
import type { SceneRecipe, SceneBudget, ComposeDecl } from "./schema.js";
import { recipeDialects } from "./dialects.js";
import { resolveDerive } from "./derive.js";
import { expandSkeleton, expandSilhouette, type SilhouetteTargets } from "./skeleton.js";
import { expandRig, type ResolvedRig } from "./rig.js";
import { expandBoneSpines } from "./boneSpine.js";
import { expandCurveSpines, type CurveSpineReport } from "./curveSpine.js";
import { expandRepeats } from "./repeat.js";
import { expandProfiles } from "./expandProfiles.js";
import { expandMirrors } from "./mirror.js";
import { expandChains } from "./chain.js";
import { checkLocRuleUsage, checkParamUnits } from "../check/units.js";

export const PIPELINE_VERSION = "scene-bake/0.5.0";

export type ProfileName = "props" | "hero" | "collision";

const NAME_PATTERN = /^[A-Za-z0-9_-]{1,64}$/;

export interface LoadedRecipe {
  readonly path: string;
  readonly normalized: SceneRecipe;
  readonly recipeHash: string;
  readonly materialHash: string;
  readonly pipelineHash: string;
  readonly seed: number;
  readonly name: string;
  readonly profile: ProfileName;
  readonly scope: "prop" | "scene";
  readonly decl: SceneDecl;
  /** 派生层解出的表达式条数（0 表示这份配方没有用派生）。 */
  readonly deriveCount: number;
  /** `repeat` 展开出的节点数（0 表示没有声明式阵列）。 */
  readonly repeatCount: number;
  /** 骨点表条目数（0 表示这份配方没有 skeleton 段）。 */
  readonly boneCount: number;
  /** 沿骨段取样的脊线条数（0 表示没有节点用 spineBone）。 */
  readonly boneSpineCount: number;
  /** 曲线脊线展开结果（0 表示没有节点把 spine 写成曲线对象）。 */
  readonly curveSpine: CurveSpineReport;
  /** 剪影目标（`skeleton.silhouette` 的函数模型采样）；缺省 = 门禁不比对剪影。 */
  readonly silhouette: SilhouetteTargets | undefined;
  /** 绑定关节表（`rig` 声明 + skeleton 骨点展开）；缺省 = 不写 skin。 */
  readonly rig: ResolvedRig | undefined;
  /** 装配模式：复用已烘好的零件；与 decl 互斥。 */
  readonly compose: ComposeDecl | null;
  readonly rules: Readonly<Record<string, ProceduralLocRule>>;
  readonly materials: ResolvedMaterials;
  readonly budget: ResolvedBudget;
  /** 表面层（fuse / 折痕 / 接触 AO / 焊接）；缺省全关，产物与历史件逐位一致。 */
  readonly surface: ResolvedSurface;
  readonly issues: readonly LocRuleIssue[];
  readonly declDiagnostics: readonly Diagnostic[];
  readonly context: LocContext;
  /** 装载期显式依赖图摘要（节点 / 边 / 命中 / 依赖）：顺序由拓扑排序导出，不再靠 pass 注释。 */
  /** 配方方言 id（`compact` 紧凑行 / `v1` 对象声明），由 `DialectRegistry` 检测得到。 */
  readonly dialect: string;
  readonly graph: RecipeGraphSummary;
}

/** 装载图的节点实现修订：pass 的语义/算法变更时递增（进 cacheKey，不进 assetHash/planHash）。 */
const LOAD_IMPL_REVISION = "1";

function deriveSeed(name: string): number {
  const hex = sha256Hex(name).slice(0, 8);
  return parseInt(hex, 16);
}

function normalizeProfile(value: unknown): ProfileName {
  if (value === undefined) return "props";
  if (value === "props" || value === "hero" || value === "collision") return value;
  throw new SceneBakeError(
    "recipe/profile-invalid",
    `未知 profile: ${String(value)}（可用: props / hero / collision）`,
  );
}

export interface LoadRecipeOptions {
  /** 命令行临时覆盖预算（仅调试用；正式判据必须写在配方里）。 */
  budgetOverride?: SceneBudget;
  /** 命令行临时覆盖表面层（仅调试/批量试跑用）。 */
  surfaceOverride?: SurfaceLayerDecl;
  /** 命名自定义 loc 规则表。 */
  customRules?: CustomLocRegistry;
}

/**
 * 装配段的校验：decl 与 compose 互斥。
 *
 * 这条互斥不是洁癖：如果两者并存，同一个场景里既有「现造几何」又有「复用零件」，
 * 那「不重复构建」就无从保证——同一片栅栏可能既被装配引进来、又被 decl 重造一遍。
 */
/**
 * B1-3：`compose.items[].xref` 校验。
 * - 只能挂在 GLB 型条目（`model`）上（Builder 件是程序化现造，没有外部文件可引用）；
 * - `asset` 必须形如 `ns/name@version` 且 version 必写（否则 `xref/version-mismatch`）；
 * - `hash` 是内容锁（`sha256:<64 hex>` 或裸 64 hex）；`update:"locked"` 必须给锁；
 * - `proxy.maxTriangles` 必须是正整数。
 */
function validateItemXref(item: Record<string, unknown>, hasModel: boolean): void {
  const xref = item.xref as Record<string, unknown> | null;
  if (!xref || typeof xref !== "object" || Array.isArray(xref)) {
    throw new SceneBakeError("recipe/compose-invalid", "compose.items[].xref 必须是对象", { item });
  }
  if (!hasModel) {
    throw new SceneBakeError("recipe/compose-invalid", "compose.items[].xref 只能用于 GLB 型条目（需要 model 字段）", { item });
  }
  const asset = xref.asset;
  const parsed = typeof asset === "string" ? parseAssetId(asset) : null;
  if (!parsed || parsed.version === undefined) {
    throw new SceneBakeError(
      "xref/version-mismatch",
      `compose.items[].xref.asset 必须形如 ns/name@version（缺版本无法锁），实际 ${String(asset)}`,
      { item, asset },
    );
  }
  if (xref.hash !== undefined) {
    if (typeof xref.hash !== "string" || !XREF_HASH_PATTERN.test(xref.hash)) {
      throw new SceneBakeError(
        "recipe/compose-invalid",
        "compose.items[].xref.hash 必须是 sha256:<64 位 hex>（或裸 64 位 hex）",
        { item, hash: xref.hash },
      );
    }
  }
  if (xref.update !== undefined && xref.update !== "locked" && xref.update !== "follow") {
    throw new SceneBakeError("recipe/compose-invalid", 'compose.items[].xref.update 只能是 "locked" 或 "follow"', {
      item,
      update: xref.update,
    });
  }
  if (xref.update === "locked" && xref.hash === undefined) {
    throw new SceneBakeError("recipe/compose-invalid", 'compose.items[].xref.update="locked" 必须同时给 hash 锁', { item });
  }
  if (xref.proxy !== undefined) {
    const proxy = xref.proxy as Record<string, unknown> | null;
    const maxTriangles = proxy && typeof proxy === "object" ? (proxy as Record<string, unknown>)["maxTriangles"] : undefined;
    if (!proxy || typeof proxy !== "object" || Array.isArray(proxy) || typeof maxTriangles !== "number" || !Number.isInteger(maxTriangles) || maxTriangles <= 0) {
      throw new SceneBakeError(
        "recipe/compose-invalid",
        "compose.items[].xref.proxy 必须是 { maxTriangles: 正整数 }",
        { item, proxy: xref.proxy },
      );
    }
  }
}

/**
 * B1-3：`compose.items[].overrides` 校验（`OverrideSet` 的受限子集，不认识的键一律显式报错，
 * 防止「写了个不存在的覆盖键，产物却静默不变」）。
 */
function validateItemOverrides(item: Record<string, unknown>): void {
  const overrides = item.overrides as Record<string, unknown> | null;
  if (!overrides || typeof overrides !== "object" || Array.isArray(overrides)) {
    throw new SceneBakeError("recipe/compose-invalid", "compose.items[].overrides 必须是对象", { item });
  }
  for (const key of Object.keys(overrides)) {
    if (key !== "transform" && key !== "material" && key !== "enabled") {
      throw new SceneBakeError(
        "recipe/compose-invalid",
        `compose.items[].overrides.${key} 不认识（可用 transform / material / enabled）`,
        { item, key },
      );
    }
  }
  if (overrides.enabled !== undefined && typeof overrides.enabled !== "boolean") {
    throw new SceneBakeError("recipe/compose-invalid", "compose.items[].overrides.enabled 必须是布尔", { item });
  }
  if (overrides.transform !== undefined) {
    const transform = overrides.transform as Record<string, unknown> | null;
    if (!transform || typeof transform !== "object" || Array.isArray(transform)) {
      throw new SceneBakeError("recipe/compose-invalid", "compose.items[].overrides.transform 必须是对象", { item });
    }
    for (const key of Object.keys(transform)) {
      if (key !== "offset" && key !== "yaw" && key !== "scale") {
        throw new SceneBakeError(
          "recipe/compose-invalid",
          `compose.items[].overrides.transform.${key} 不认识（可用 offset / yaw / scale）`,
          { item, key },
        );
      }
    }
    if (transform.offset !== undefined && (!Array.isArray(transform.offset) || transform.offset.length !== 3 || transform.offset.some((v) => typeof v !== "number" || !Number.isFinite(v)))) {
      throw new SceneBakeError("recipe/compose-invalid", "compose.items[].overrides.transform.offset 必须是 3 元有限数数组", { item });
    }
    if (transform.yaw !== undefined && (typeof transform.yaw !== "number" || !Number.isFinite(transform.yaw))) {
      throw new SceneBakeError("recipe/compose-invalid", "compose.items[].overrides.transform.yaw 必须是有限数", { item });
    }
    if (transform.scale !== undefined && (typeof transform.scale !== "number" || !Number.isFinite(transform.scale) || transform.scale <= 0)) {
      throw new SceneBakeError("recipe/compose-invalid", "compose.items[].overrides.transform.scale 必须是正有限数", { item });
    }
  }
  if (overrides.material !== undefined) {
    const material = overrides.material as Record<string, unknown> | null;
    if (!material || typeof material !== "object" || Array.isArray(material)) {
      throw new SceneBakeError("recipe/compose-invalid", "compose.items[].overrides.material 必须是对象", { item });
    }
    for (const key of Object.keys(material)) {
      if (key !== "slot") {
        throw new SceneBakeError("recipe/compose-invalid", `compose.items[].overrides.material.${key} 不认识（可用 slot）`, { item, key });
      }
    }
    if (material.slot !== undefined) {
      const slot = material.slot as Record<string, unknown> | null;
      if (!slot || typeof slot !== "object" || Array.isArray(slot)) {
        throw new SceneBakeError("recipe/compose-invalid", "compose.items[].overrides.material.slot 必须是 { 槽 id: 材质 id }", { item });
      }
      for (const [slotId, target] of Object.entries(slot)) {
        if (slotId.length === 0 || typeof target !== "string" || target.length === 0) {
          throw new SceneBakeError("recipe/compose-invalid", `compose.items[].overrides.material.slot.${slotId} 必须是材质 id 字符串`, { item, slotId });
        }
      }
    }
  }
}

/** xref 锁格式：`sha256:<64 hex>` 或裸 64 hex。 */
const XREF_HASH_PATTERN = /^(?:sha256:)?[0-9a-fA-F]{64}$/;

function normalizeCompose(value: unknown, decl: unknown, recipePath: string): ComposeDecl | null {
  if (value === undefined || value === null) return null;
  if (decl !== undefined) {
    throw new SceneBakeError(
      "recipe/compose-conflict",
      "decl 与 compose 不能同时出现：装配模式只复用已有零件，不重复建模",
      { path: recipePath },
    );
  }
  const compose = value as { items?: unknown };
  if (!Array.isArray(compose.items) || compose.items.length === 0) {
    throw new SceneBakeError("recipe/compose-invalid", "compose.items 必须是非空数组", { path: recipePath });
  }
  for (const item of compose.items as Record<string, unknown>[]) {
    const hasModel = typeof item.model === "string" && item.model.length > 0;
    const hasKind = typeof item.kind === "string" && item.kind.length > 0;
    if (hasModel === hasKind) {
      throw new SceneBakeError(
        "recipe/compose-invalid",
        "compose.items[].model 与 kind 必须二选一（GLB 型给 model，Builder 型给 kind）",
        { item },
      );
    }
    if (item.params !== undefined && (!item.params || typeof item.params !== "object" || Array.isArray(item.params))) {
      throw new SceneBakeError("recipe/compose-invalid", "compose.items[].params 必须是对象", { item });
    }
    if (item.id !== undefined && (typeof item.id !== "string" || item.id.length === 0)) {
      throw new SceneBakeError("recipe/compose-invalid", "compose.items[].id 必须是非空字符串", { item });
    }
    if (item.bindings !== undefined) {
      if (!item.bindings || typeof item.bindings !== "object" || Array.isArray(item.bindings)) {
        throw new SceneBakeError("recipe/compose-invalid", "compose.items[].bindings 必须是对象", { item });
      }
      for (const [name, value] of Object.entries(item.bindings as Record<string, unknown>)) {
        if (typeof value !== "string" && typeof value !== "number" && typeof value !== "boolean") {
          throw new SceneBakeError(
            "recipe/compose-invalid",
            `compose.items[].bindings.${name} 只能是字符串/数字/布尔（不进函数、不进嵌套）`,
            { item, binding: name },
          );
        }
      }
    }
    if (item.xref !== undefined) {
      validateItemXref(item, hasModel);
    }
    if (item.overrides !== undefined) {
      validateItemOverrides(item);
    }
    if (item.constraints !== undefined) {
      if (!Array.isArray(item.constraints)) {
        throw new SceneBakeError("recipe/compose-invalid", "compose.items[].constraints 必须是数组", { item });
      }
      for (const constraint of item.constraints as Record<string, unknown>[]) {
        if (
          !constraint ||
          constraint.kind !== "align" &&
          constraint.kind !== "butt" &&
          constraint.kind !== "fit" &&
          constraint.kind !== "mirror"
        ) {
          throw new SceneBakeError(
            "recipe/compose-invalid",
            "compose.items[].constraints[].kind 只能是 align / butt / fit / mirror（fit/mirror 由求解层拒绝）",
            { item, constraint },
          );
        }
        if (typeof constraint.target !== "string" || constraint.target.length === 0) {
          throw new SceneBakeError("recipe/compose-invalid", "compose.items[].constraints[].target 必须是非空字符串", {
            item,
            constraint,
          });
        }
        for (const axisKey of ["axis", "targetAxis"] as const) {
          const axis = constraint[axisKey];
          if (axis !== undefined && axis !== "x" && axis !== "y" && axis !== "z") {
            throw new SceneBakeError(
              "recipe/compose-invalid",
              `compose.items[].constraints[].${axisKey} 只能是 x / y / z`,
              { item, constraint },
            );
          }
        }
      }
    }
  }
  return compose as unknown as ComposeDecl;
}

/**
 * 读取配方并展开 `base` 链。
 *
 * `base` 只做顶层浅合并：模板提供 parts / repeat / materials / budget，
 * 单件文件只需覆盖 seed / vars。依赖仍留在同一目录，不跨产品边界。
 */
function readRecipeSource(path: string, seen: Set<string>, deps: Set<string>, isRoot = true): Record<string, unknown> {
  if (seen.has(path)) {
    throw new SceneBakeError("recipe/base-cycle", `配方 base 出现循环引用: ${path}`, { path });
  }
  seen.add(path);
  if (isRoot) deps.add(path);
  const raw = readJson<Record<string, unknown>>(path);
  if (!raw || typeof raw !== "object" || Array.isArray(raw)) {
    throw new SceneBakeError("recipe/invalid", `配方不是对象: ${path}`, { path });
  }
  let merged = raw;
  if (raw["base"] !== undefined) {
    if (typeof raw["base"] !== "string" || raw["base"].length === 0) {
      throw new SceneBakeError("recipe/base-invalid", "base 必须是非空文件路径", { path });
    }
    const basePath = resolve(dirname(path), raw["base"]);
    deps.add(basePath);
    const base = readRecipeSource(basePath, seen, deps, false);
    const { base: _base, ...overlay } = raw;
    // vars 是派生量表：base 提供派生公式，变体提供 L/W/H 实参，两者必须合并成一张表，
    // 不能让变体的 vars 整体顶掉 base 的派生量。
    const vars = { ...(base.vars ?? {}), ...(overlay.vars ?? {}) };
    merged = { ...base, ...overlay, ...(overlay.vars !== undefined ? { vars } : {}) };
  }
  return resolvePalette(merged, path, deps);
}

/** `pal` 指向同目录的材质表；materials 里的字符串按 id 换成完整行。 */
function resolvePalette(raw: Record<string, unknown>, path: string, deps: Set<string>): Record<string, unknown> {
  const pal = raw["pal"];
  if (pal === undefined) return raw;
  if (typeof pal !== "string" || pal.length === 0) {
    throw new SceneBakeError("recipe/palette-invalid", "pal 必须是非空文件路径", { path });
  }
  const palettePath = resolve(dirname(path), pal);
  deps.add(palettePath);
  const palette = readJson<Record<string, unknown>>(palettePath);
  const materials = raw["materials"];
  if (!Array.isArray(materials)) return raw;
  return {
    ...raw,
    materials: materials.map((row) => {
      if (typeof row !== "string") return row;
      const full = palette[row];
      if (full === undefined) {
        throw new SceneBakeError("recipe/palette-missing", `材质表缺少 ${row}`, { path, id: row });
      }
      return full;
    }),
  };
}

export function loadRecipe(recipePath: string, options: LoadRecipeOptions = {}): LoadedRecipe {
  const absolute = resolve(recipePath);
  const visitedFiles = new Set<string>();
  const rawValue = readRecipeSource(absolute, new Set(), visitedFiles);

  if (!rawValue || typeof rawValue !== "object" || Array.isArray(rawValue)) {
    throw new SceneBakeError("recipe/invalid", `配方不是对象: ${absolute}`, { path: absolute });
  }
  // 紧凑配方可以省略 id：文件名就是产品名。标准配方仍可显式写 id，两者都接受。
  // 方言检测与降级统一收口在 DialectRegistry（compact / v1）：本函数不再做 `isCompactRecipe` 分支。
  const fallbackId = basename(absolute, ".json");
  const detected = recipeDialects.resolve(rawValue);
  if (!detected) {
    throw new SceneBakeError(
      "recipe/invalid",
      `无法识别配方方言（需为紧凑行 parts 数组或 scene-recipe/v1 对象）: ${absolute}`,
      { path: absolute },
    );
  }
  const dialect = detected.id;
  const raw = detected.lower({ raw: rawValue, fallbackId });
  if (typeof raw.id !== "string" || raw.id.length === 0) raw.id = fallbackId;

  if (raw.schema !== undefined && raw.schema !== "scene-recipe/v1") {
    throw new SceneBakeError("recipe/schema-unsupported", `不支持的配方 schema: ${String(raw.schema)}`, {
      schema: raw.schema,
    });
  }
  if (typeof raw.id !== "string" || !NAME_PATTERN.test(raw.id)) {
    throw new SceneBakeError(
      "recipe/name-invalid",
      `配方 id 必须是 ${NAME_PATTERN}（产品文件名直接取它）: ${String(raw.id)}`,
      { id: raw.id },
    );
  }
  const compose = normalizeCompose(raw.compose, raw.decl, absolute);
  if (!compose) {
    if (!raw.decl || typeof raw.decl !== "object") {
      throw new SceneBakeError("recipe/decl-missing", "配方缺少 decl（SceneDecl），也没有 compose 段", { path: absolute });
    }
    if (!Array.isArray(raw.decl.nodes)) {
      throw new SceneBakeError("recipe/decl-invalid", "decl.nodes 必须是数组", { path: absolute });
    }
    if (!raw.decl.locs || typeof raw.decl.locs !== "object") {
      throw new SceneBakeError("recipe/decl-invalid", "decl.locs 必须是对象", { path: absolute });
    }
  }

  const profile = normalizeProfile(raw.profile);
  const scope = raw.scope === "scene" ? "scene" : "prop";
  const seed = typeof raw.seed === "number" && Number.isFinite(raw.seed) ? raw.seed : deriveSeed(raw.id);

  const materialDecls = Array.isArray(raw.materials) ? [...raw.materials] : [];
  const materialLibrary = Array.isArray(raw.materialLibrary) ? [...raw.materialLibrary] : [];
  // 集中材质库条目展开为材质声明：配方 `materials[]` 只在需要本次覆盖/追加时写。
  for (const entry of materialLibrary) {
    if (entry && entry.id && !materialDecls.some((item) => item && item.id === entry.id)) {
      materialDecls.push(entry);
    }
  }
  if (!materialDecls.some((item) => item && item.id === DEFAULT_MATERIAL.id)) {
    materialDecls.unshift(DEFAULT_MATERIAL);
  }

  const budget = mergeBudget(raw.budget, options.budgetOverride);
  const surface = resolveSurface((raw as { surface?: SurfaceLayerDecl }).surface, options.surfaceOverride);
  const custom = options.customRules ?? {};
  const materials = resolveMaterials(materialDecls, budget.maxTextureSize, budget.textures, materialLibrary);

  // ─── 装载图（显式依赖 + 拓扑求值 + 节点级内容寻址缓存）─────────────────────
  //
  // 依赖边就是语义：skeleton → repeat → profiles → derive → curveSpines → boneSpines
  // → chains → mirrors。求值顺序由 `IrGraph.topoOrder()` 导出（缺依赖/成环直接报错），
  // 不再靠「这一趟写在上一趟下面」的注释。每个节点带语义指纹，`implRevision` 进缓存键。
  interface SourceOut {
    readonly raw: SceneRecipe;
  }
  interface SkeletonOut {
    readonly bones: ReturnType<typeof expandSkeleton> | undefined;
    readonly silhouette: SilhouetteTargets | undefined;
  }
  interface RepeatOut {
    readonly decl: SceneDecl;
    readonly count: number;
  }
  interface ProfilesOut {
    readonly decl: SceneDecl;
  }
  interface DeriveOut {
    readonly decl: SceneDecl;
    readonly locRules: Record<string, unknown> | undefined;
    readonly expressionCount: number;
  }
  interface CurveOut {
    readonly decl: SceneDecl;
    readonly report: CurveSpineReport;
  }
  interface BoneSpineOut {
    readonly decl: SceneDecl;
    readonly spineCount: number;
  }
  interface DeclOut {
    readonly decl: SceneDecl;
  }

  const graph = new IrGraph();
  const rev = LOAD_IMPL_REVISION;
  const composeMode = compose !== null;

  graph.add<SourceOut>({
    id: "lower.source",
    op: "lower.source",
    deps: [],
    implRevision: rev,
    fingerprint: contentHash({ dialect, rawValue, fallbackId }),
    compute: () => ({ raw }),
  });

  graph.add<SkeletonOut>({
    id: "lower.skeleton",
    op: "lower.skeleton",
    deps: ["lower.source"],
    implRevision: rev,
    fingerprint: contentHash({ skeleton: raw.skeleton ?? null, compose: composeMode }),
    compute: (inputs) => {
      const source = inputs.get("lower.source") as SourceOut;
      if (composeMode || !source.raw.skeleton) return { bones: undefined, silhouette: undefined };
      return {
        bones: expandSkeleton(source.raw.skeleton),
        silhouette: expandSilhouette(source.raw.skeleton.silhouette),
      };
    },
  });

  graph.add<RepeatOut | null>({
    id: "lower.repeat",
    op: "lower.repeat",
    deps: ["lower.source"],
    implRevision: rev,
    fingerprint: contentHash({
      id: raw.id,
      version: raw.version ?? 1,
      decl: raw.decl ?? null,
      repeat: raw.repeat ?? null,
      vars: raw.vars ?? null,
      compose: composeMode,
    }),
    compute: (inputs) => {
      const source = inputs.get("lower.source") as SourceOut;
      if (composeMode) return null;
      const expanded = expandRepeats(source.raw.decl as SceneDecl, source.raw.repeat, source.raw.vars ?? {});
      return { decl: expanded.decl, count: expanded.count };
    },
  });

  graph.add<ProfilesOut | null>({
    id: "lower.profiles",
    op: "lower.profiles",
    deps: ["lower.repeat"],
    implRevision: rev,
    fingerprint: "",
    compute: (inputs) => {
      const repeated = inputs.get("lower.repeat") as RepeatOut | null;
      if (!repeated) return null;
      // 剖面公式必须在计划之前展开：批次的几何缓存键按参数分桶，计划与烘焙若看到
      // 不同形态（公式 vs 站表），同一节点会算出两个 key（bake/batch-unknown）。
      return { decl: expandProfiles(repeated.decl) };
    },
  });

  graph.add<DeriveOut | null>({
    id: "lower.derive",
    op: "lower.derive",
    deps: ["lower.profiles", "lower.skeleton", "lower.source"],
    implRevision: rev,
    fingerprint: contentHash({
      locRules: raw.locRules ?? null,
      vars: raw.vars ?? null,
      skeleton: raw.skeleton ?? null,
      compose: composeMode,
    }),
    compute: (inputs) => {
      const profiles = inputs.get("lower.profiles") as ProfilesOut | null;
      if (!profiles) return null;
      const source = inputs.get("lower.source") as SourceOut;
      const skeleton = inputs.get("lower.skeleton") as SkeletonOut;
      // 派生层在装载阶段调用，而不是在 props 里调用：`@head.size.0 * 1.06` 必须在
      // 计划之前就变成数字，否则同一个节点会在不同批里解出不同形状（批次缓存按键分桶）。
      // 落点规则一起解：`@loc.headAt.origin.1` 让「头发垂到哪」锚在骨架上。
      // 骨架先展开：`@bone.ankleL.1` 要在同一次派生里就能引用。
      const derived = resolveDerive(profiles.decl, source.raw.locRules, {
        bones: skeleton.bones as unknown as Record<string, unknown> | undefined,
        vars: source.raw.vars,
      });
      return {
        decl: derived.decl,
        locRules: derived.locRules as unknown as Record<string, unknown> | undefined,
        expressionCount: derived.expressionCount,
      };
    },
  });

  graph.add<CurveOut>({
    id: "lower.curves",
    op: "lower.curves",
    deps: ["lower.derive"],
    implRevision: rev,
    fingerprint: "",
    compute: (inputs) => {
      const derived = inputs.get("lower.derive") as DeriveOut | null;
      const derivedDecl: SceneDecl = derived
        ? derived.decl
        : { id: raw.id, version: raw.version ?? 1, matrix: {}, locs: {}, placements: [], nodes: [] };
      // 曲线脊线必须排在派生之后：控制点常写成 `@bone.hip.0`，派生没解完就采不出数字。
      // 也要排在骨段取样之前：`spineBone` 是「沿骨段现取」，曲线是「按控制点采」，两者互斥。
      const result = expandCurveSpines(derivedDecl);
      return { decl: result.decl, report: result.report };
    },
  });

  graph.add<BoneSpineOut | null>({
    id: "lower.boneSpines",
    op: "lower.boneSpines",
    deps: ["lower.curves", "lower.skeleton"],
    implRevision: rev,
    fingerprint: "",
    compute: (inputs) => {
      const curves = inputs.get("lower.curves") as CurveOut;
      const skeleton = inputs.get("lower.skeleton") as SkeletonOut;
      if (!skeleton.bones) return null;
      // 骨段取样必须排在派生之后：from/to 指的就是骨点表，骨架没展开时无从取值。
      const result = expandBoneSpines(
        curves.decl,
        skeleton.bones as unknown as Record<string, number | readonly number[]>,
      );
      return { decl: result.decl, spineCount: result.spineCount };
    },
  });

  graph.add<DeclOut>({
    id: "lower.chains",
    op: "lower.chains",
    deps: ["lower.boneSpines", "lower.curves", "lower.skeleton"],
    implRevision: rev,
    fingerprint: "",
    compute: (inputs) => {
      const curves = inputs.get("lower.curves") as CurveOut;
      const boneSpines = inputs.get("lower.boneSpines") as BoneSpineOut | null;
      const skeleton = inputs.get("lower.skeleton") as SkeletonOut;
      const base = boneSpines?.decl ?? curves.decl;
      if (!skeleton.bones || !boneSpines) return { decl: base };
      // 骨链（chain）也排在派生之后：它要算「一条腿/一条胳膊」每段的站点与越界，
      // 需要骨点数字；展开后是显式 spine + radii，与手写版同构。
      return {
        decl: expandChains(
          boneSpines.decl,
          skeleton.bones as unknown as Record<string, number | readonly number[]>,
        ),
      };
    },
  });

  graph.add<DeclOut>({
    id: "lower.mirrors",
    op: "lower.mirrors",
    deps: ["lower.chains"],
    implRevision: rev,
    fingerprint: "",
    compute: (inputs) => {
      const chained = inputs.get("lower.chains") as DeclOut;
      // 镜像必须在派生之后：落点坐标要已经是数字，才能把 pos.x 取负。
      return { decl: expandMirrors(chained.decl) };
    },
  });

  const evaluated = evaluateGraph(graph, { cache: recipeGraphCache });
  const outputs = evaluated.outputs;
  const sourceOut = outputs.get("lower.source") as SourceOut;
  const skeletonOut = outputs.get("lower.skeleton") as SkeletonOut;
  const repeatOut = outputs.get("lower.repeat") as RepeatOut | null;
  const profilesOut = outputs.get("lower.profiles") as ProfilesOut | null;
  const deriveOut = outputs.get("lower.derive") as DeriveOut | null;
  const curveOut = outputs.get("lower.curves") as CurveOut;
  const boneSpineOut = outputs.get("lower.boneSpines") as BoneSpineOut | null;
  const decl = (outputs.get("lower.mirrors") as DeclOut).decl;

  // 单位校验必须发生在派生之前：`@x.size.0` 解成数字之后，「这是直径还是半径」就无从判断了。
  const unitIssues = profilesOut ? checkParamUnits(profilesOut.decl) : [];
  const locRuleDecls = (deriveOut?.locRules ?? raw.locRules) as unknown as Parameters<typeof bindLocRules>[0];
  const rules = bindLocRules(locRuleDecls, custom);
  const issues = validateLocRules(locRuleDecls, custom);
  const deadIssues = checkLocRuleUsage(decl, locRuleDecls);

  const normalized: SceneRecipe = { ...raw, materials: materialDecls, profile, seed, scope };
  const rig = compose ? undefined : expandRig(raw.rig, skeletonOut.bones, raw.skeleton);
  const recipeHash = contentHash({ ...normalized, decl: raw.decl, compose: raw.compose });
  const materialHash = contentHash({ materialDecls, compose: raw.compose ?? null });
  const pipelineHash = contentHash({
    version: PIPELINE_VERSION,
    profile,
    scope,
    budget,
    materialHash,
    rig: raw.rig ?? null,
  });

  // ─── 跨配方依赖登记（反向索引：改模板/调色板/材质/零件时查受影响配方）───
  const dependencies: DependencyRef[] = [];
  for (const file of [...visitedFiles].sort()) dependencies.push({ kind: "recipe", key: file });
  for (const entry of materialDecls) {
    if (entry && typeof entry.id === "string" && entry.id.length > 0) {
      dependencies.push({ kind: "material", key: entry.id });
    }
  }
  if (compose) {
    for (const item of compose.items as readonly { readonly model?: unknown; readonly xref?: { readonly asset?: unknown } }[]) {
      if (typeof item.model === "string" && item.model.length > 0) {
        dependencies.push({ kind: "asset", key: resolve(dirname(absolute), item.model) });
      }
      // B1-3：外部引用按资产身份也登记一条依赖（反查「谁引用了 prop/fence_panel@2」）。
      if (item.xref && typeof item.xref.asset === "string" && item.xref.asset.length > 0) {
        dependencies.push({ kind: "asset", key: `xref:${item.xref.asset}` });
      }
    }
  }
  recipeDependencyIndex.record(absolute, dependencies);
  const graphSummary = summarizeRecipeGraph(graph, evaluated, dependencies, dialect);

  return {
    path: absolute,
    normalized,
    recipeHash,
    materialHash,
    pipelineHash,
    seed,
    name: sourceOut.raw.id,
    profile,
    scope,
    decl,
    deriveCount: deriveOut?.expressionCount ?? 0,
    repeatCount: repeatOut?.count ?? 0,
    boneCount: skeletonOut.bones ? Object.keys(skeletonOut.bones).length : 0,
    boneSpineCount: boneSpineOut?.spineCount ?? 0,
    curveSpine: curveOut.report,
    silhouette: skeletonOut.silhouette,
    rig,
    compose,
    rules,
    materials,
    budget,
    surface,
    issues,
    declDiagnostics: compose ? [] : [...validateSceneDecl(decl), ...unitIssues, ...deadIssues],
    // 派生失败时 validation 之前就抛错了，因此这里只需报告「派生用了几条表达式」。
    context: { seed },
    dialect,
    graph: graphSummary,
  };
}
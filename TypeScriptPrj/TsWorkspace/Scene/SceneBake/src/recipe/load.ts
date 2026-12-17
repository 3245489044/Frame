/**
 * 配方装载：读 JSON → 结构校验 → 注入默认材质 → 绑定 loc 规则 → 合并预算 → 算哈希。
 *
 * 装载只做「把声明变成可执行对象」，不产出 ScenePlan（那是 plan 节点的事）。
 */

import type { Diagnostic, LocContext, ProceduralLocRule, SceneDecl } from "scene-framework";
import { validateSceneDecl } from "scene-framework";
import { SceneBakeError } from "../errors.js";
import { contentHash, sha256Hex } from "../hash.js";
import { readJson } from "../io.js";
import { resolve, dirname, basename } from "node:path";
import { type ResolvedBudget, type ResolvedSurface, type SurfaceLayerDecl, mergeBudget, resolveSurface } from "./budget.js";
import { type CustomLocRegistry, type LocRuleIssue, bindLocRules, validateLocRules } from "./locRules.js";
import { DEFAULT_MATERIAL, type ResolvedMaterials, resolveMaterials } from "./materials.js";
import type { SceneRecipe, SceneBudget, ComposeDecl } from "./schema.js";
import { expandCompactRecipe, isCompactRecipe } from "./compact.js";
import { resolveDerive } from "./derive.js";
import { expandSkeleton, expandSilhouette, type SilhouetteTargets } from "./skeleton.js";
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
}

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
function readRecipeSource(path: string, seen: Set<string>): Record<string, unknown> {
  if (seen.has(path)) {
    throw new SceneBakeError("recipe/base-cycle", `配方 base 出现循环引用: ${path}`, { path });
  }
  seen.add(path);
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
    const base = readRecipeSource(basePath, seen);
    const { base: _base, ...overlay } = raw;
    // vars 是派生量表：base 提供派生公式，变体提供 L/W/H 实参，两者必须合并成一张表，
    // 不能让变体的 vars 整体顶掉 base 的派生量。
    const vars = { ...(base.vars ?? {}), ...(overlay.vars ?? {}) };
    merged = { ...base, ...overlay, ...(overlay.vars !== undefined ? { vars } : {}) };
  }
  return resolvePalette(merged, path);
}

/** `pal` 指向同目录的材质表；materials 里的字符串按 id 换成完整行。 */
function resolvePalette(raw: Record<string, unknown>, path: string): Record<string, unknown> {
  const pal = raw["pal"];
  if (pal === undefined) return raw;
  if (typeof pal !== "string" || pal.length === 0) {
    throw new SceneBakeError("recipe/palette-invalid", "pal 必须是非空文件路径", { path });
  }
  const palette = readJson<Record<string, unknown>>(resolve(dirname(path), pal));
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
  const rawValue = readRecipeSource(absolute, new Set());

  if (!rawValue || typeof rawValue !== "object" || Array.isArray(rawValue)) {
    throw new SceneBakeError("recipe/invalid", `配方不是对象: ${absolute}`, { path: absolute });
  }
  // 紧凑配方可以省略 id：文件名就是产品名。标准配方仍可显式写 id，两者都接受。
  const fallbackId = basename(absolute, ".json");
  const compact = isCompactRecipe(rawValue) ? rawValue : null;
  const raw = compact ? expandCompactRecipe(compact, fallbackId) : (rawValue as unknown as SceneRecipe);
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

  // 装配模式的 decl 是合成的空壳：类型需要它，但计划由 compose 求解。
  //
  // 派生层在装载阶段调用，而不是在 props 里调用：`@head.size.0 * 1.06` 必须在
  // 计划之前就变成数字，否则同一个节点会在不同批里解出不同形状（批次缓存按键分桶）。
  // 落点规则一起解：`@loc.headAt.origin.1` 让「头发垂到哪」锚在骨架上。
  // 骨架先展开：`@bone.ankleL.1` 要在同一次派生里就能引用，否则「先解派生、再解骨架」
  // 会让引用它的分量为未解，整份配方落到 derive/unresolved。
  const bones = !compose && raw.skeleton ? expandSkeleton(raw.skeleton) : undefined;
  const silhouette = !compose && raw.skeleton ? expandSilhouette(raw.skeleton.silhouette) : undefined;
  const expandedRaw = compose
    ? null
    : expandRepeats(raw.decl as SceneDecl, raw.repeat, raw.vars ?? {});
  // 剖面公式必须在计划之前展开：批次的几何缓存键按参数分桶，计划与烘焙若看到
  // 不同形态（公式 vs 站表），同一节点会算出两个 key（bake/batch-unknown）。
  const expanded = expandedRaw && { ...expandedRaw, decl: expandProfiles(expandedRaw.decl) };
  // 单位校验必须发生在派生之前：`@x.size.0` 解成数字之后，「这是直径还是半径」就无从判断了。
  const unitIssues = expanded ? checkParamUnits(expanded.decl) : [];
  const derived = compose
    ? null
    : resolveDerive(expanded!.decl, raw.locRules, {
        bones: bones as unknown as Record<string, unknown> | undefined,
        vars: raw.vars,
      });
  const derivedDecl: SceneDecl = derived
    ? derived.decl
    : { id: raw.id, version: raw.version ?? 1, matrix: {}, locs: {}, placements: [], nodes: [] };
  // 曲线脊线必须排在派生之后：控制点常写成 `@bone.hip.0`，派生没解完就采不出数字。
  // 也要排在骨段取样之前：`spineBone` 是「沿骨段现取」，曲线是「按控制点采」，两者互斥；
  // 同存的节点由 spineBone 覆盖（那是更具体的意图），所以曲线先跑。
  const curveSpines = expandCurveSpines(derivedDecl);
  // 骨段取样必须排在派生之后：from/to 指的就是骨点表，骨架没展开时无从取值。
  const boneSpines = bones
    ? expandBoneSpines(curveSpines.decl, bones as unknown as Record<string, number | readonly number[]>)
    : null;
  // 骨链（chain）也排在派生之后：它要算「一条腿/一条胳膊」每段的站点与越界，
  // 需要骨点数字；展开后是显式 spine + radii，与手写版同构。
  const chained =
    bones && boneSpines
      ? expandChains(boneSpines.decl, bones as unknown as Record<string, number | readonly number[]>)
      : boneSpines?.decl ?? curveSpines.decl;
  // 镜像必须在派生之后：落点坐标要已经是数字，才能把 pos.x 取负。
  // 展开后节点数会变多（一件对称件 = 原件 + 镜像件），计划与门禁看到的是同一份展开结果。
  const decl: SceneDecl = expandMirrors(chained);
  const locRuleDecls = (derived?.locRules ?? raw.locRules) as unknown as Parameters<typeof bindLocRules>[0];
  const rules = bindLocRules(locRuleDecls, custom);
  const issues = validateLocRules(locRuleDecls, custom);
  const deadIssues = checkLocRuleUsage(decl, locRuleDecls);

  const normalized: SceneRecipe = { ...raw, materials: materialDecls, profile, seed, scope };
  const recipeHash = contentHash({ ...normalized, decl: raw.decl, compose: raw.compose });
  const materialHash = contentHash({ materialDecls, compose: raw.compose ?? null });
  const pipelineHash = contentHash({
    version: PIPELINE_VERSION,
    profile,
    scope,
    budget,
    materialHash,
  });

  return {
    path: absolute,
    normalized,
    recipeHash,
    materialHash,
    pipelineHash,
    seed,
    name: raw.id,
    profile,
    scope,
    decl,
    deriveCount: derived?.expressionCount ?? 0,
    repeatCount: expanded?.count ?? 0,
    boneCount: bones ? Object.keys(bones).length : 0,
    boneSpineCount: boneSpines?.spineCount ?? 0,
    curveSpine: curveSpines.report,
    silhouette,
    compose,
    rules,
    materials,
    budget,
    surface,
    issues,
    declDiagnostics: compose ? [] : [...validateSceneDecl(decl), ...unitIssues, ...deadIssues],
    // 派生失败时 validation 之前就抛错了，因此这里只需报告「派生用了几条表达式」。
    context: { seed },
  };
}

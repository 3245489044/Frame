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
import { resolve } from "node:path";
import { type ResolvedBudget, mergeBudget } from "./budget.js";
import { type CustomLocRegistry, type LocRuleIssue, bindLocRules, validateLocRules } from "./locRules.js";
import { DEFAULT_MATERIAL, type ResolvedMaterials, resolveMaterials } from "./materials.js";
import type { SceneRecipe, SceneBudget } from "./schema.js";

export const PIPELINE_VERSION = "scene-bake/0.1.0";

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
  readonly rules: Readonly<Record<string, ProceduralLocRule>>;
  readonly materials: ResolvedMaterials;
  readonly budget: ResolvedBudget;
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
  /** 命名自定义 loc 规则表。 */
  customRules?: CustomLocRegistry;
}

export function loadRecipe(recipePath: string, options: LoadRecipeOptions = {}): LoadedRecipe {
  const absolute = resolve(recipePath);
  const raw = readJson<SceneRecipe>(absolute);

  if (!raw || typeof raw !== "object") {
    throw new SceneBakeError("recipe/invalid", `配方不是对象: ${absolute}`, { path: absolute });
  }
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
  if (!raw.decl || typeof raw.decl !== "object") {
    throw new SceneBakeError("recipe/decl-missing", "配方缺少 decl（SceneDecl）", { path: absolute });
  }
  if (!Array.isArray(raw.decl.nodes)) {
    throw new SceneBakeError("recipe/decl-invalid", "decl.nodes 必须是数组", { path: absolute });
  }
  if (!raw.decl.locs || typeof raw.decl.locs !== "object") {
    throw new SceneBakeError("recipe/decl-invalid", "decl.locs 必须是对象", { path: absolute });
  }

  const profile = normalizeProfile(raw.profile);
  const scope = raw.scope === "scene" ? "scene" : "prop";
  const seed = typeof raw.seed === "number" && Number.isFinite(raw.seed) ? raw.seed : deriveSeed(raw.id);

  const materialDecls = Array.isArray(raw.materials) ? [...raw.materials] : [];
  if (!materialDecls.some((item) => item && item.id === DEFAULT_MATERIAL.id)) {
    materialDecls.unshift(DEFAULT_MATERIAL);
  }

  const budget = mergeBudget(raw.budget, options.budgetOverride);
  const custom = options.customRules ?? {};
  const rules = bindLocRules(raw.locRules, custom);
  const issues = validateLocRules(raw.locRules, custom);
  const materials = resolveMaterials(materialDecls, budget.maxTextureSize);

  const normalized: SceneRecipe = { ...raw, materials: materialDecls, profile, seed, scope };
  const recipeHash = contentHash({ ...normalized, decl: raw.decl });
  const materialHash = contentHash(materialDecls);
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
    decl: raw.decl,
    rules,
    materials,
    budget,
    issues,
    declDiagnostics: validateSceneDecl(raw.decl),
    context: { seed },
  };
}

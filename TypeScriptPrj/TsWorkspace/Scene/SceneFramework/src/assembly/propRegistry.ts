/**
 * 参数化道具注册表：族名 → 构建器，运行时按参数出配方。
 *
 * 两条来源合并成同一张表：
 *   1. 手写构建器（集装箱五型）：拓扑里有真分支与派生阵列，写成函数更清楚。
 *   2. 运行时反推（registerRecipeGroup）：喂进同族的若干样品配方，就地推出参数模型。
 *      没有任何预生成的数据文件或代码文件——模型是运行时算出来的，缓存在这张表里。
 *
 * 运行时用法：
 *   registerRecipeGroup("mun_dumpster", [..同族配方..]);       // 或由宿主批量喂入
 *   buildProp("mun_dumpster", { span: 1.95, palette: "green" }, { seed: 2026120902 });
 */
import { CONTAINER_GROUPS } from "./archetypeContainer.js";
import { inferGroup } from "./archetypeInfer.js";
import { buildPropRecipe, paramDefaults } from "./archetypeRuntime.js";
import type { CompactRecipe, ParamValues, PropGroup, RecipeOptions } from "./archetypeRuntime.js";

export const PROP_GROUPS: Record<string, PropGroup> = { ...CONTAINER_GROUPS };

/** 登记/覆盖一个反推组；返回该族每个样品对应的重建参数（按传入顺序），无解返回 null */
export function registerRecipeGroup(group: string, recipes: CompactRecipe[]): ParamValues[] | null {
  const inferred = inferGroup(group, recipes);
  if (!inferred) return null;
  PROP_GROUPS[group] = inferred.propGroup;
  return inferred.samples;
}

/** 批量登记：{ 族名: 配方[] }；返回每族的样品参数（反推失败的族不出现） */
export function registerRecipeGroups(map: Record<string, CompactRecipe[]>): Record<string, ParamValues[]> {
  const out: Record<string, ParamValues[]> = {};
  for (const [group, recipes] of Object.entries(map)) {
    const samples = registerRecipeGroup(group, recipes);
    if (samples) out[group] = samples;
  }
  return out;
}

export function hasPropGroup(group: string): boolean {
  return Object.prototype.hasOwnProperty.call(PROP_GROUPS, group);
}

export function listPropGroups(): string[] {
  return Object.keys(PROP_GROUPS);
}

/** 该组的默认参数（不含 seed） */
export function propDefaults(group: string): ParamValues {
  const g = PROP_GROUPS[group];
  if (!g) throw new Error(`archetype/unsupported-group: 未参数化 ${group}`);
  return paramDefaults(g);
}

export function buildProp(group: string, params: ParamValues, opts: RecipeOptions): CompactRecipe {
  const g = PROP_GROUPS[group];
  if (!g) throw new Error(`archetype/unsupported-group: 未参数化 ${group}`);
  return buildPropRecipe(group, g, params, opts);
}

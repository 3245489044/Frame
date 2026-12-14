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
import { NameRegistry } from "../core/registry.js";
import { CONTAINER_GROUPS } from "./archetypeContainer.js";
import { inferGroup } from "./archetypeInfer.js";
import { buildPropRecipe, paramDefaults } from "./archetypeRuntime.js";
import type { CompactRecipe, ParamValues, PropGroup, RecipeOptions } from "./archetypeRuntime.js";

/** 内部注册表：承载族名 → 参数模型。 */
const groups = new NameRegistry<PropGroup>();
for (const [group, propGroup] of Object.entries(CONTAINER_GROUPS)) {
  groups.override(group, propGroup);
}

/**
 * 族名 → 参数模型的只读视图（与内部注册表实时同步）。
 * 保留原 Record 导出形态，兼容既有调用方按键读取；写入请走 `registerRecipeGroup`。
 */
export const PROP_GROUPS: Record<string, PropGroup> = new Proxy(groups, {
  get(target, prop: string) {
    return target.get(prop);
  },
  ownKeys(target) {
    return target.listNames();
  },
  getOwnPropertyDescriptor() {
    return { enumerable: true, configurable: true };
  },
  has(target, prop: string) {
    return target.has(prop);
  },
}) as unknown as Record<string, PropGroup>;

/** 登记/覆盖一个反推组；返回该族每个样品对应的重建参数（按传入顺序），无解返回 null */
export function registerRecipeGroup(group: string, recipes: CompactRecipe[]): ParamValues[] | null {
  const inferred = inferGroup(group, recipes);
  if (!inferred) return null;
  groups.override(group, inferred.propGroup);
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
  return groups.has(group);
}

export function listPropGroups(): string[] {
  return [...groups.listNames()];
}

/** 该组的默认参数（不含 seed） */
export function propDefaults(group: string): ParamValues {
  const g = groups.get(group);
  if (!g) throw new Error(`archetype/unsupported-group: 未参数化 ${group}`);
  return paramDefaults(g);
}

export function buildProp(group: string, params: ParamValues, opts: RecipeOptions): CompactRecipe {
  const g = groups.get(group);
  if (!g) throw new Error(`archetype/unsupported-group: 未参数化 ${group}`);
  return buildPropRecipe(group, g, params, opts);
}

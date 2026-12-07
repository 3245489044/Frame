/**
 * 参数化道具注册表：族名 → 构建器，运行时按参数出配方。
 *
 * 这是「模型能在程序内通过参数改」的入口：
 *   buildProp("mun_dumpster", { span: 1.9, palette: "green" }, { seed: 2026120900 })
 * 返回的是紧凑配方对象，可直接交给烘焙 / 运行时装配，不需要任何外部 JSON。
 */
import { CONTAINER_GROUPS } from "./archetypeContainer.js";
import { SYNTH_GROUPS } from "./parametricProps.js";
import { buildPropRecipe, paramDefaults } from "./archetypeRuntime.js";
import type { CompactRecipe, ParamValues, PropGroup, RecipeOptions } from "./archetypeRuntime.js";

export const PROP_GROUPS: Record<string, PropGroup> = { ...CONTAINER_GROUPS, ...SYNTH_GROUPS };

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

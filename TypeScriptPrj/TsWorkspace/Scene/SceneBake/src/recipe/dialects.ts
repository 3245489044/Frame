/**
 * 配方方言注册表（M3 · 方言收口）。
 *
 * 每个方言是一个前端：`detect(raw)` 判定输入归属，`lower(raw, fallbackId)` 把它降级为
 * 统一的 `SceneRecipe`（v1 归一化形态）。`loadRecipe` 只调用 `recipeDialects.lower(...)`，
 * 不再在装载流程里散落 `isCompactRecipe` / `raw.decl` / `raw.compose` 之类的判定分支。
 *
 * 现有方言：
 *   - `compact`：legacy 紧凑行（顶层 `parts: [...]`），由 `expandCompactRecipe` 归一为 v1；
 *   - `v1`：对象声明（`schema: "scene-recipe/v1"` 或缺省，含 `decl` 或 `compose` 段）。
 *
 * 新增方言：在此文件定义一个 `RecipeDialect` 并 `.define(...)` 到 `recipeDialects`；注册顺序
 * 即检测顺序（更特异的方言先注册）。
 */

import { expandCompactRecipe, isCompactRecipe } from "./compact.js";
import type { SceneRecipe } from "./schema.js";

export interface DialectLowerInput {
  readonly raw: unknown;
  /** 配方文件名（去扩展名），紧凑方言省略 `id` 时作为产品名。 */
  readonly fallbackId: string;
}

export interface RecipeDialect {
  readonly id: string;
  detect(raw: unknown): boolean;
  lower(input: DialectLowerInput): SceneRecipe;
}

function isRecord(value: unknown): value is Record<string, unknown> {
  return value !== null && typeof value === "object" && !Array.isArray(value);
}

/** legacy 紧凑行方言（顶层 `parts` 数组）。 */
export const compactDialect: RecipeDialect = {
  id: "compact",
  detect: (raw) => isCompactRecipe(raw),
  lower: ({ raw, fallbackId }) => expandCompactRecipe(raw as Parameters<typeof expandCompactRecipe>[0], fallbackId),
};

/**
 * v1 对象声明方言：任何非紧凑对象的配方一律交给 v1 通道（`schema` 校验、`decl`/`compose`
 * 校验仍由 load 按原错误码给出，保持既有诊断口径不变）。必须注册在 `compact` 之后。
 */
export const v1Dialect: RecipeDialect = {
  id: "v1",
  detect: (raw) => isRecord(raw),
  lower: ({ raw }) => raw as SceneRecipe,
};

export class DialectRegistry {
  private readonly entries: RecipeDialect[] = [];

  define(dialect: RecipeDialect): this {
    if (this.entries.some((entry) => entry.id === dialect.id)) {
      throw new Error(`DialectRegistry: 重复注册方言 "${dialect.id}"`);
    }
    this.entries.push(dialect);
    return this;
  }

  list(): readonly RecipeDialect[] {
    return this.entries;
  }

  ids(): string[] {
    return this.entries.map((entry) => entry.id);
  }

  /** 找到第一个 `detect` 命中的方言；没有命中返回 null（由调用方给出结构错误）。 */
  resolve(raw: unknown): RecipeDialect | null {
    return this.entries.find((entry) => entry.detect(raw)) ?? null;
  }

  /** 检测并降级；命中方言的 `lower` 负责产出归一化 SceneRecipe。 */
  lower(raw: unknown, fallbackId: string): { readonly dialect: string; readonly recipe: SceneRecipe } {
    const dialect = this.resolve(raw);
    if (!dialect) throw new Error(`DialectRegistry: 无法识别配方方言（可用：${this.ids().join(" / ")}）`);
    return { dialect: dialect.id, recipe: dialect.lower({ raw, fallbackId }) };
  }
}

/** 装载入口使用的方言注册表（注册顺序 = 检测顺序：compact 先于 v1）。 */
export const recipeDialects = new DialectRegistry().define(compactDialect).define(v1Dialect);
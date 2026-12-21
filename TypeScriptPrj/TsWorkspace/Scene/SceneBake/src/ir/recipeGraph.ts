/**
 * 配方装载图的运行时支撑（IR 内核 · 求值缓存与依赖索引）。
 *
 * `load.ts` 用 `scene-framework` 的 `IrGraph` 把装配链显式化为节点图（依赖 = 边、顺序 = 拓扑序），
 * 本模块提供三样东西：
 *   1. `recipeGraphCache`：节点级内容寻址缓存（跨件、跨批共享；命中时深拷贝，避免下游改写污染缓存）；
 *   2. `recipeDependencyIndex`：跨配方反向索引（改模板基类 / 调色板 / 材质时，可查受影响配方）；
 *   3. `summarizeRecipeGraph`：把求值轨迹压成可进 report/诊断的稳定摘要（含 hits/misses）。
 */

import type { GraphCache, EvaluateGraphResult, IrGraph } from "scene-framework";
import { DependencyIndex, MemoryGraphCache, type DependencyRef } from "scene-framework";

/** 命中时返回深拷贝的节点缓存：节点输出是纯 JSON 值，缓存只读。 */
export class CloningGraphCache implements GraphCache {
  private readonly inner = new MemoryGraphCache();

  get(key: string): unknown {
    const value = this.inner.get(key);
    if (value === undefined) return undefined;
    return structuredClone(value);
  }

  set(key: string, value: unknown): void {
    this.inner.set(key, structuredClone(value));
  }

  clear(): void {
    this.inner.clear();
  }

  stats(): { readonly hits: number; readonly misses: number; readonly entries: number } {
    return this.inner.stats();
  }
}

/** 进程内共享的配方装载节点缓存（键含内容指纹 + 实现修订，跨配方可安全复用）。 */
export const recipeGraphCache = new CloningGraphCache();

/** 跨配方依赖反向索引（owner = 配方绝对路径）。 */
export const recipeDependencyIndex = new DependencyIndex();

export interface RecipeGraphNode {
  readonly id: string;
  readonly op: string;
  readonly deps: readonly string[];
  readonly fingerprint: string;
  readonly implRevision: string;
  readonly cacheKey: string;
  readonly hit: boolean;
}

export interface RecipeGraphSummary {
  /** 配方入口方言 id（`compact` / `v1`）；由 `DialectRegistry` 检测。 */
  readonly dialect: string;
  readonly nodes: readonly RecipeGraphNode[];
  readonly edges: readonly (readonly [string, string])[];
  readonly dependencies: readonly DependencyRef[];
  readonly hits: number;
  readonly misses: number;
}

/** 由图 + 求值轨迹构造可序列化摘要。 */
export function summarizeRecipeGraph(
  graph: IrGraph,
  result: EvaluateGraphResult,
  dependencies: readonly DependencyRef[],
  dialect = "v1",
): RecipeGraphSummary {
  const nodes: RecipeGraphNode[] = result.trace.map((entry) => {
    const node = graph.require(entry.id);
    return {
      id: entry.id,
      op: entry.op,
      deps: [...node.deps],
      fingerprint: entry.fingerprint,
      implRevision: entry.implRevision,
      cacheKey: entry.cacheKey,
      hit: entry.hit,
    };
  });
  const edges: [string, string][] = [];
  for (const node of nodes) {
    for (const dep of node.deps) edges.push([dep, node.id]);
  }
  return {
    dialect,
    nodes,
    edges,
    dependencies: [...dependencies],
    hits: result.hits,
    misses: result.misses,
  };
}
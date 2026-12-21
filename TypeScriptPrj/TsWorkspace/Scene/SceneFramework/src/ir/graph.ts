/**
 * 显式 IR 依赖图 + 节点级求值器（IR 内核 · 求值层）。
 *
 * 对应 Blender 的 Depsgraph 最核心的三件事：
 *   1. 依赖是显式的边（`deps`），求值顺序由拓扑排序导出，而不是靠「pass 写在上下行」；
 *   2. 原数据（`fingerprint`）与求值结果分离；节点可独立重算；
 *   3. 内容寻址的节点级缓存键：`op + fingerprint + implRevision + context + 子节点键`，
 *      实现代码修订（`implRevision`）进缓存键，而不进对外的资产身份哈希。
 *
 * 本文件不依赖 THREE / THREE 场景：节点的输入输出是任意值，由调用方决定语义。
 */

import { canonicalJson, sha256Hex } from "../cache/contentAddress.js";

export class IrGraphError extends Error {
  readonly code: "ir/duplicate-node" | "ir/unknown-node" | "ir/dep-missing" | "ir/cycle";
  constructor(code: IrGraphError["code"], message: string) {
    super(message);
    this.name = "IrGraphError";
    this.code = code;
  }
}

export interface IrNode<TOut = unknown> {
  /** 稳定节点 id（图内唯一）。 */
  readonly id: string;
  /** 节点类型（如 `lower.compact`、`lower.repeat`、`generator.sweep`）。 */
  readonly op: string;
  /** 显式依赖（其他节点 id）。 */
  readonly deps: readonly string[];
  /** 语义指纹：本节点独占的输入（配方字节摘要 / 参数 / 种子…）；不含实现版本。 */
  readonly fingerprint: string;
  /** 实现修订：生成/求值算法变化时递增；进 `cacheKey`，不进 `assetHash`。 */
  readonly implRevision?: string;
  /** 纯函数求值：只读依赖节点的输出。 */
  compute(inputs: ReadonlyMap<string, unknown>): TOut;
}

export class IrGraph {
  private readonly nodes = new Map<string, IrNode>();

  add<TOut>(node: IrNode<TOut>): this {
    if (this.nodes.has(node.id)) {
      throw new IrGraphError("ir/duplicate-node", `IR 图节点 id 重复: ${node.id}`);
    }
    this.nodes.set(node.id, node as IrNode);
    return this;
  }

  has(id: string): boolean {
    return this.nodes.has(id);
  }

  size(): number {
    return this.nodes.size;
  }

  require(id: string): IrNode {
    const node = this.nodes.get(id);
    if (!node) throw new IrGraphError("ir/unknown-node", `IR 图不存在节点: ${id}`);
    return node;
  }

  /** 拓扑序（依赖在前）；缺依赖 / 成环直接报错，不留「隐式顺序」。 */
  topoOrder(): string[] {
    const visiting = new Set<string>();
    const visited = new Set<string>();
    const order: string[] = [];
    const visit = (id: string, trail: string[]): void => {
      if (visited.has(id)) return;
      const node = this.nodes.get(id);
      if (!node) throw new IrGraphError("ir/dep-missing", `IR 节点 ${trail[trail.length - 1]} 依赖了不存在的 ${id}`);
      if (visiting.has(id)) {
        const start = trail.indexOf(id);
        throw new IrGraphError("ir/cycle", `IR 图成环: ${[...trail.slice(Math.max(0, start)), id].join(" → ")}`);
      }
      visiting.add(id);
      for (const dep of node.deps) visit(dep, [...trail, id]);
      visiting.delete(id);
      visited.add(id);
      order.push(id);
    };
    for (const id of this.nodes.keys()) visit(id, []);
    return order;
  }

  /** 直接依赖本节点的节点（反向索引）。 */
  dependentsOf(id: string): string[] {
    const out: string[] = [];
    for (const node of this.nodes.values()) {
      if (node.deps.includes(id)) out.push(node.id);
    }
    return out.sort();
  }

  /** 全图反向索引：被依赖 id → 依赖它的节点 id 列表（排序后输出，稳定可对拍）。 */
  reverseIndex(): Map<string, string[]> {
    const index = new Map<string, string[]>();
    for (const node of this.nodes.values()) {
      for (const dep of node.deps) {
        const list = index.get(dep) ?? [];
        list.push(node.id);
        index.set(dep, list);
      }
    }
    const sorted = new Map<string, string[]>();
    for (const key of [...index.keys()].sort()) sorted.set(key, [...index.get(key)!].sort());
    return sorted;
  }

  /** 求 `only` 所需的最小祖先闭包；`only` 缺省 = 全图。 */
  closure(only?: readonly string[]): string[] {
    const order = this.topoOrder();
    if (!only) return order;
    const needed = new Set<string>();
    const visit = (id: string): void => {
      if (needed.has(id)) return;
      const node = this.nodes.get(id);
      if (!node) throw new IrGraphError("ir/unknown-node", `IR 图不存在节点: ${id}`);
      needed.add(id);
      for (const dep of node.deps) visit(dep);
    };
    for (const id of only) visit(id);
    return order.filter((id) => needed.has(id));
  }
}

// ─── 节点级缓存 ───────────────────────────────────────────────────────

export interface GraphCache {
  get(key: string): unknown;
  set(key: string, value: unknown): void;
}

export class MemoryGraphCache implements GraphCache {
  private readonly entries = new Map<string, unknown>();
  private hitCount = 0;
  private missCount = 0;

  get(key: string): unknown {
    if (this.entries.has(key)) {
      this.hitCount += 1;
      return this.entries.get(key);
    }
    this.missCount += 1;
    return undefined;
  }

  set(key: string, value: unknown): void {
    this.entries.set(key, value);
  }

  has(key: string): boolean {
    return this.entries.has(key);
  }

  clear(): void {
    this.entries.clear();
  }

  stats(): { readonly hits: number; readonly misses: number; readonly entries: number } {
    return { hits: this.hitCount, misses: this.missCount, entries: this.entries.size };
  }

  static hasValue(cache: GraphCache, key: string): boolean {
    return cache instanceof MemoryGraphCache ? cache.has(key) : cache.get(key) !== undefined;
  }
}

/** 缓存未命中的哨兵（节点输出允许为 `undefined`，但不鼓励）。 */

/**
 * 节点缓存键：`op + fingerprint + implRevision + context + 子节点键`。
 * 只影响「要不要重算」；对外身份哈希（assetHash）不包含它。
 */
export function nodeCacheKey(
  node: Pick<IrNode, "op" | "fingerprint" | "implRevision">,
  depKeys: Readonly<Record<string, string>>,
  context = "",
): string {
  const digest = sha256Hex(
    canonicalJson({
      op: node.op,
      fingerprint: node.fingerprint,
      impl: node.implRevision ?? "1",
      context,
      deps: depKeys,
    }),
  );
  return `${node.op}/v1:${digest}`;
}

export interface NodeTrace {
  readonly id: string;
  readonly op: string;
  readonly fingerprint: string;
  readonly implRevision: string;
  readonly cacheKey: string;
  readonly hit: boolean;
}

export interface EvaluateGraphOptions {
  readonly cache?: GraphCache;
  /** 评估上下文（如档位 `tier=hero`）；进缓存键，不改进节点指纹。 */
  readonly context?: string;
  /** 只求这些节点及其祖先闭包（缺省全图）。 */
  readonly only?: readonly string[];
}

export interface EvaluateGraphResult {
  readonly outputs: ReadonlyMap<string, unknown>;
  readonly trace: readonly NodeTrace[];
  readonly hits: number;
  readonly misses: number;
}

/**
 * 按显式依赖求值整张图。
 * 缓存命中直接复用输出；未命中调用 `node.compute(inputs)` 并写回。
 */
export function evaluateGraph(graph: IrGraph, options: EvaluateGraphOptions = {}): EvaluateGraphResult {
  const context = options.context ?? "";
  const cache = options.cache;
  const order = graph.closure(options.only);
  const outputs = new Map<string, unknown>();
  const keys = new Map<string, string>();
  const trace: NodeTrace[] = [];
  let hits = 0;
  let misses = 0;

  for (const id of order) {
    const node = graph.require(id);
    const depKeys: Record<string, string> = {};
    for (const dep of [...node.deps].sort()) depKeys[dep] = keys.get(dep) ?? "";
    const cacheKey = nodeCacheKey(node, depKeys, context);
    keys.set(id, cacheKey);

    let hit = false;
    let value: unknown;
    const cached = cache ? cache.get(cacheKey) : undefined;
    if (cache && cached !== undefined) {
      value = cached;
      hit = true;
      hits += 1;
    } else {
      const inputs = new Map<string, unknown>();
      for (const dep of node.deps) inputs.set(dep, outputs.get(dep));
      value = node.compute(inputs);
      misses += 1;
      cache?.set(cacheKey, value);
    }
    outputs.set(id, value);
    trace.push({
      id,
      op: node.op,
      fingerprint: node.fingerprint,
      implRevision: node.implRevision ?? "1",
      cacheKey,
      hit,
    });
  }
  return { outputs, trace, hits, misses };
}

// ─── 跨资产依赖反向索引 ───────────────────────────────────────────────

export interface DependencyRef {
  /** 依赖种类：`template` / `palette` / `material` / `asset` / `recipe`… */
  readonly kind: string;
  /** 依赖的稳定键（路径 / id）。 */
  readonly key: string;
}

/**
 * 跨配方/跨资产的反向索引：改一个模板基类、调色板或共享零件时，
 * 可以查询「哪些资产受影响」，而不必整库重烘。
 */
export class DependencyIndex {
  private readonly owners = new Map<string, DependencyRef[]>();
  private readonly reverse = new Map<string, Set<string>>();

  static refKey(ref: DependencyRef): string {
    return `${ref.kind}:${ref.key}`;
  }

  /** 登记 owner（如配方路径 / 资产 id）及其依赖；可重复调用（覆盖旧依赖）。 */
  record(owner: string, dependencies: readonly DependencyRef[]): void {
    const previous = this.owners.get(owner);
    if (previous) {
      for (const ref of previous) this.reverse.get(DependencyIndex.refKey(ref))?.delete(owner);
    }
    const unique = new Map<string, DependencyRef>();
    for (const ref of dependencies) unique.set(DependencyIndex.refKey(ref), ref);
    const list = [...unique.values()].sort((a, b) =>
      DependencyIndex.refKey(a) < DependencyIndex.refKey(b) ? -1 : 1,
    );
    this.owners.set(owner, list);
    for (const ref of list) {
      const key = DependencyIndex.refKey(ref);
      const set = this.reverse.get(key) ?? new Set<string>();
      set.add(owner);
      this.reverse.set(key, set);
    }
  }

  /** 依赖了 `(kind, key)` 的全部 owner（排序）。 */
  dependents(kind: string, key: string): string[] {
    return [...(this.reverse.get(`${kind}:${key}`) ?? [])].sort();
  }

  dependenciesOf(owner: string): readonly DependencyRef[] {
    return this.owners.get(owner) ?? [];
  }

  ownerList(): string[] {
    return [...this.owners.keys()].sort();
  }

  clear(): void {
    this.owners.clear();
    this.reverse.clear();
  }
}
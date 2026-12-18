/**
 * 语义图通用机制：稳定父子边构造 + 图完整性校验（重复 id、边端点、孤儿、缺父子边）。
 * 领域规则（哪些 kind 必须有哪些字段）由调用方以 extraIssues 端口注入。
 */

export interface GraphNodeShape {
  readonly id: string;
  readonly kind: string;
  readonly parentId?: string;
}

export interface GraphEdgeShape {
  readonly id: string;
  readonly from: string;
  readonly to: string;
  readonly relation: string;
}

export type EdgeIdFn<TRelation extends string = string> = (from: string, to: string, relation: TRelation) => string;

export const defaultEdgeId: EdgeIdFn = (from, to, relation) => `${relation}:${from}->${to}`;

/** 按 parentId 构造去重的父子双向边（child-of / contains）。 */
export function buildParentEdges<TNode extends GraphNodeShape, TRelation extends string = string>(
  nodes: readonly TNode[],
  edgeId: EdgeIdFn<TRelation> = defaultEdgeId as EdgeIdFn<TRelation>,
  containsRelation: TRelation = 'contains' as TRelation,
  childRelation: TRelation = 'child-of' as TRelation,
): GraphEdgeShape[] {
  const edges: GraphEdgeShape[] = [];
  const seen = new Set<string>();
  const push = (from: string, to: string, relation: TRelation): void => {
    const id = edgeId(from, to, relation);
    if (seen.has(id)) return;
    seen.add(id);
    edges.push({ id, from, to, relation });
  };
  for (const node of nodes) {
    if (!node.parentId) continue;
    push(node.id, node.parentId, childRelation);
    push(node.parentId, node.id, containsRelation);
  }
  return edges;
}

export interface ValidateGraphInput<TNode extends GraphNodeShape, TEdge extends GraphEdgeShape> {
  readonly nodes: readonly TNode[];
  readonly edges: readonly TEdge[];
  readonly rootId?: string;
  readonly rootKind?: string;
  /** 计入父子关系的边类型（缺省 contains / child-of / belongs-to）。 */
  readonly parentRelations?: readonly string[];
  /** 领域附加校验：返回问题文案列表。 */
  readonly extraIssues?: (
    node: TNode,
    context: { readonly byId: ReadonlyMap<string, TNode>; readonly parentEdges: ReadonlySet<string> },
  ) => readonly string[];
}

/** 校验图完整性，返回问题列表；空数组表示完整。 */
export function validateGraph<TNode extends GraphNodeShape, TEdge extends GraphEdgeShape>(
  input: ValidateGraphInput<TNode, TEdge>,
): string[] {
  const issues: string[] = [];
  const parentRelations = input.parentRelations ?? ['child-of', 'belongs-to', 'contains'];
  const byId = new Map<string, TNode>();
  for (const node of input.nodes) {
    if (byId.has(node.id)) issues.push(`重复节点 ${node.id}`);
    byId.set(node.id, node);
  }
  if (input.rootId !== undefined) {
    const root = byId.get(input.rootId);
    if (!root || (input.rootKind !== undefined && root.kind !== input.rootKind)) {
      issues.push(`缺根节点 ${input.rootId}`);
    }
  }
  const parentEdges = new Set<string>();
  for (const edge of input.edges) {
    if (!byId.has(edge.from)) issues.push(`边 ${edge.id} 起点不存在 ${edge.from}`);
    if (!byId.has(edge.to)) issues.push(`边 ${edge.id} 终点不存在 ${edge.to}`);
    if (parentRelations.includes(edge.relation)) parentEdges.add(`${edge.from}=>${edge.to}`);
  }
  for (const node of input.nodes) {
    if (node.id === input.rootId) continue;
    if (!node.parentId) {
      issues.push(`节点 ${node.id} 缺 parentId`);
      continue;
    }
    const parent = byId.get(node.parentId);
    if (!parent) {
      issues.push(`节点 ${node.id} 父节点不存在 ${node.parentId}`);
      continue;
    }
    if (!parentEdges.has(`${node.id}=>${node.parentId}`) && !parentEdges.has(`${node.parentId}=>${node.id}`)) {
      issues.push(`节点 ${node.id} 与父节点 ${node.parentId} 之间缺父子边`);
    }
    if (input.extraIssues) issues.push(...input.extraIssues(node, { byId, parentEdges }));
  }
  return issues;
}

/**
 * 父节点回落链：按候选顺序取第一个在现有节点集合中存在的 id；都不存在返回 fallback。
 * 用于构件 `parentId` 缺失或指向不存在节点时按 room → level → root 逐级回落。
 */
export function resolveParentChain(
  candidates: readonly (string | undefined)[],
  existingIds: ReadonlySet<string>,
  fallback: string,
): string {
  for (const candidate of candidates) {
    if (candidate && existingIds.has(candidate)) return candidate;
  }
  return fallback;
}

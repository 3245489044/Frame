/**
 * 图算子（通用）：沿开放边做邻接洪水填充，返回可达节点集合。
 * 纯函数：不改边、不读随机。
 */

export interface GraphEdge<TNode extends string = string> {
  readonly a: TNode;
  readonly b: TNode;
  readonly open: boolean;
}

/**
 * 从根集合出发，沿 open 边扩散，返回所有可达节点。
 * 重复调用幂等；根集合外的节点只有经开放边才能被纳入。
 */
export function floodReach<TNode extends string>(
  edges: readonly GraphEdge<TNode>[],
  roots: readonly TNode[],
): Set<TNode> {
  const reached = new Set<TNode>(roots);
  let grew = true;
  while (grew) {
    grew = false;
    for (const edge of edges) {
      if (!edge.open) continue;
      const a = reached.has(edge.a);
      const b = reached.has(edge.b);
      if (a === b) continue;
      reached.add(edge.a);
      reached.add(edge.b);
      grew = true;
    }
  }
  return reached;
}
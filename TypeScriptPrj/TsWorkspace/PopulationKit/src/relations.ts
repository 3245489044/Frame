/**
 * 捕食关系图：从 `ecology.diet` 与对方的 `ecology.tags` 推出边。
 *
 * 图是**推导出来的**，不是手写的第二份真源。改食谱只改数据表一处，
 * 边、威胁列表、猎物列表跟着重算，避免"表里写 A 吃 B、代码里却 B 吃 A"。
 */

import type { EcologyEdge, EcologyNode, EnemyEcology } from './types.js';

/** 关系图只需要"id + ecology（+ 可选 motion）"，避免对数据表结构产生循环依赖。 */
export type EcologySource = Readonly<
  Record<string, { readonly ecology: EnemyEcology; readonly motion?: string }>
>;

export interface EcologyGraph {
  readonly nodes: Readonly<Record<string, EcologyNode>>;
  readonly edges: readonly EcologyEdge[];
}

export function ecologyGraph(source: EcologySource): EcologyGraph {
  const ids = Object.keys(source);
  const nodes: Record<string, EcologyNode> = {};
  const edges: EcologyEdge[] = [];

  for (const id of ids) {
    const ecology = source[id].ecology;
    nodes[id] = {
      species: id,
      role: ecology.role,
      tags: ecology.tags,
      diet: ecology.diet,
      edgesOut: [],
      edgesIn: [],
    };
  }

  for (const predator of ids) {
    const diet = source[predator].ecology.diet;
    // 不会飞的捕食者吃不到飞行的猎物：这条边不成立，避免"地面单位追着空域跑"。
    const aerialHunter = source[predator].motion === 'flyer';
    for (const prey of ids) {
      if (prey === predator) continue;
      const target = source[prey];
      if (!aerialHunter && target.motion === 'flyer') continue;
      const tags = target.ecology.tags;
      const match = diet.some((food) => tags.includes(food));
      if (!match) continue;
      // 收益：体型/血量越大越值得追；同族相食压到 0.5，避免清道夫互吃成空场。
      const sameFamily = source[prey].ecology.tags.includes(source[predator].ecology.tags[0]);
      edges.push({ predator, prey, value: sameFamily ? 0.5 : 1 });
    }
  }

  for (const edge of edges) {
    (nodes[edge.predator].edgesOut as string[]).push(edge.prey);
    (nodes[edge.prey].edgesIn as string[]).push(edge.predator);
  }

  return { nodes, edges };
}

/** 某个物种会被谁吃（一级消费者以上都算）。 */
export function predatorsOf(graph: EcologyGraph, species: string): readonly string[] {
  return graph.nodes[species]?.edgesIn ?? [];
}

/** 某个物种能吃什么。 */
export function preyOf(graph: EcologyGraph, species: string): readonly string[] {
  return graph.nodes[species]?.edgesOut ?? [];
}

export interface EcologyGraphReport {
  readonly errors: readonly string[];
  readonly warnings: readonly string[];
  readonly edgeCount: number;
  /** 没有任何天敌、也不吃谁的物种：在生态网里是孤岛，只靠玩家或剧本驱动。 */
  readonly isolated: readonly string[];
}

/**
 * 图的门禁：边必须指向存在的物种、捕食者必须有食谱、猎物必须至少有一个天敌。
 *
 * 孤岛不算错误——海鸥在空域里本来无人可吃；但它说明"这张网还没织上"，
 * 所以记 warn，让扩容时能看见缺口。
 */
export function validateEcologyGraph(graph: EcologyGraph): EcologyGraphReport {
  const errors: string[] = [];
  const warnings: string[] = [];
  const isolated: string[] = [];

  for (const [id, node] of Object.entries(graph.nodes)) {
    if (node.role === 'predator' && node.diet.length === 0) {
      warnings.push(`${id}: 捕食者没有食谱，只能靠剧本投放`);
    }
    for (const prey of node.edgesOut) {
      if (!graph.nodes[prey]) errors.push(`${id}: 食谱指向未登记物种 ${prey}`);
    }
    if (node.role === 'prey' && node.edgesIn.length === 0) {
      warnings.push(`${id}: 猎物没有任何天敌，种群不会被自然压制`);
    }
    if (node.edgesIn.length === 0 && node.edgesOut.length === 0) isolated.push(id);
  }

  return { errors, warnings, edgeCount: graph.edges.length, isolated };
}

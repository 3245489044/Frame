/**
 * `SceneDecl` 增量改写器。
 *
 * 产品侧有四处（围合外壳、建筑外壳、建筑基座、地形）都在做同一件事：
 * 复制 `nodes/locs/matrix` 三个容器 → 每加一个节点就手写 `m.<id>` 坐标 + loc 条目 + 节点条目 → 拼回去。
 * 三处容器的复制顺序、key 命名、`rot` 缺省值各写一遍，改一处漏一处就是
 * "节点存在但落点找不到"或"落点指向不存在的 matrix 键"，而且只有跑起来才炸。
 *
 * 这里把这件事收成一次调用：`edit.node(...)` 自动补 `loc`、`matrix[key]`、`nodes` 三件套。
 * 容器**首次改动时才复制**，因此"什么都不加"的路径与原实现一样返回原对象，节点表逐位不变。
 *
 * 用法：
 *
 * ```ts
 * const edit = editDecl(decl);
 * edit.node({ id: 'shell.tower.0', kind: 'layout.tower', pos: [x, 0, z], params, tags: ['shell'] });
 * edit.mapNode((node) => node.kind === 'layout.wall' ? raise(node) : node);
 * const next = edit.done();
 * ```
 */

import type { ColliderDecl, LocDecl, NodeDecl, SceneDecl, TransformDecl } from './decl.js';
import type { Vec3Input } from './math/vec3.js';

export interface NodeEdit {
  /** 节点 id；缺省也是 loc key 与 matrix 键的来源。 */
  readonly id: string;
  readonly kind: string;
  /** loc key；缺省与 `id` 相同。 */
  readonly loc?: string;
  /** matrix 键；缺省 `m.<id>`。 */
  readonly key?: string;
  /** 世界坐标。给 `string` 表示直接引用已有 matrix 键，不再写矩阵。 */
  readonly pos: Vec3Input | string;
  /** 欧拉角（XYZ 弧度）；缺省 `[0, 0, 0]`。 */
  readonly rot?: Vec3Input;
  readonly scale?: Vec3Input;
  readonly params?: Readonly<Record<string, unknown>>;
  readonly tags?: readonly string[];
  readonly collider?: ColliderDecl;
}

export class SceneDeclEditor {
  private matrix: Record<string, TransformDecl> | null = null;
  private locs: Record<string, LocDecl> | null = null;
  private nodes: NodeDecl[] | null = null;

  constructor(private readonly decl: SceneDecl) {}

  /** 追加一个内容节点，并保证 `matrix`/`locs`/`nodes` 三处同时就位。 */
  node(edit: NodeEdit): this {
    const loc = edit.loc ?? edit.id;
    const matrix = this.ensureMatrix();
    const locs = this.ensureLocs();
    const nodes = this.ensureNodes();

    if (typeof edit.pos === 'string') {
      // 引用已有键：只补 loc，不动矩阵（调用方可能已经写好别的变换）。
      locs[loc] = { at: edit.pos };
    } else {
      const key = edit.key ?? `m.${edit.id}`;
      matrix[key] = {
        pos: edit.pos,
        rot: edit.rot ?? [0, 0, 0],
        ...(edit.scale ? { scale: edit.scale } : {}),
      };
      locs[loc] = { at: key };
    }

    nodes.push({
      id: edit.id,
      loc,
      kind: edit.kind,
      ...(edit.params ? { params: edit.params } : {}),
      ...(edit.collider ? { collider: edit.collider } : {}),
      ...(edit.tags ? { tags: edit.tags } : {}),
    });
    return this;
  }

  /** 就地改写已有节点（例如按角色抬立面高度）；返回 `null` 表示删除。 */
  mapNode(mapper: (node: NodeDecl) => NodeDecl | null): this {
    const nodes = this.ensureNodes();
    for (let i = 0; i < nodes.length; i += 1) {
      const next = mapper(nodes[i]!);
      if (next === null) {
        nodes.splice(i, 1);
        i -= 1;
        continue;
      }
      nodes[i] = next;
    }
    return this;
  }

  /** 直接改写已有 matrix 条目（抬坐标、改朝向）；键不存在就新建。 */
  transform(key: string, patch: (current: TransformDecl | undefined) => TransformDecl): this {
    const matrix = this.ensureMatrix();
    matrix[key] = patch(matrix[key]);
    return this;
  }

  /** 交回新声明；没动过的容器保持原引用，便于上层做 `===` 短路。 */
  done(): SceneDecl {
    const matrix = this.matrix;
    const locs = this.locs;
    const nodes = this.nodes;
    if (!matrix && !locs && !nodes) return this.decl;
    return {
      ...this.decl,
      ...(matrix ? { matrix } : {}),
      locs: locs ?? this.decl.locs,
      nodes: nodes ?? this.decl.nodes,
    };
  }

  private ensureMatrix(): Record<string, TransformDecl> {
    this.matrix ??= { ...(this.decl.matrix ?? {}) };
    return this.matrix;
  }

  private ensureLocs(): Record<string, LocDecl> {
    this.locs ??= { ...this.decl.locs };
    return this.locs;
  }

  private ensureNodes(): NodeDecl[] {
    this.nodes ??= [...this.decl.nodes];
    return this.nodes;
  }
}

export function editDecl(decl: SceneDecl): SceneDeclEditor {
  return new SceneDeclEditor(decl);
}
/**
 * 字符串标识并查集（路径压缩）：分量并簇、走廊连通、分组归并共用同一份实现。
 * 纯算法、零依赖、无外部状态。
 */
export class UnionFind {
  private readonly parent = new Map<string, string>();

  /** 查根；未登记先自关联并做路径压缩。 */
  find(id: string): string {
    const parent = this.parent.get(id);
    if (!parent) {
      this.parent.set(id, id);
      return id;
    }
    if (parent === id) return id;
    const root = this.find(parent);
    this.parent.set(id, root);
    return root;
  }

  /** 合并两个分量；根不同时挂到同一根下。 */
  union(a: string, b: string): void {
    const ra = this.find(a);
    const rb = this.find(b);
    if (ra !== rb) this.parent.set(ra, rb);
  }
}

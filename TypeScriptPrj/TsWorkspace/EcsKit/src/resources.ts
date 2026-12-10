/**
 * 世界级单例资源桶（通用）。
 *
 * ECS 管的是"每实体一份"的状态；配置表、随机源、事件出口、空间索引这些
 * "全世界一份"的东西不属于任何实体，也不该塞进某个组件的第 0 行。
 * C# 侧这类对象挂在 `EcsWorld` 的字段/注入上；这里给一个类型化的键值桶：
 *
 * ```ts
 * const world = new World();
 * world.resources.set('time', { now: 0 });
 * const time = world.resources.require<{ now: number }>('time');
 * ```
 *
 * 只用 string key，不做 symbol 重载：重放/热更时 key 必须能打印出来对账。
 * 类型参数是调用方的承诺，本类不做运行时校验（不做反射式类型检查）。
 */
export class ResourceStore {
  private readonly values = new Map<string, unknown>();

  /** 写回并返回同一个值，便于链式装配。 */
  set<T>(key: string, value: T): T {
    if (!key) throw new Error('ResourceStore 的 key 不能为空');
    this.values.set(key, value);
    return value;
  }

  get<T>(key: string): T | undefined {
    return this.values.get(key) as T | undefined;
  }

  require<T>(key: string): T {
    const value = this.values.get(key);
    if (value === undefined) throw new Error(`缺少资源: ${key}（装配阶段先 resources.set）`);
    return value as T;
  }

  has(key: string): boolean {
    return this.values.has(key);
  }

  delete(key: string): boolean {
    return this.values.delete(key);
  }

  clear(): void {
    this.values.clear();
  }

  keys(): string[] {
    return [...this.values.keys()];
  }
}

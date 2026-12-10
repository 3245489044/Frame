/**
 * 实体的两种"外部台账"：按业务键索引（`EntityTable`）与按出生顺序排队（`EntityQueue`）。
 *
 * 它们都不是玩法概念：一个管"业务键 ↔ 句柄"的映射，一个管"谁先来的"。之所以放进内核，
 * 是因为这两个模式在每个产品里都会以手写 `Map` + `indexOf` + `splice` 的形式重写一遍，
 * 而它们共享同一条**必须遵守的纪律**：
 *
 * > 实体被销毁时，台账里的那一项必须自动摘掉。
 *
 * 漏摘的表现是"句柄指着一个已经回收的槽位"——版本位能挡住误用，但挡不住"按旧句柄
 * 找目标"这种静默错误（`tryGet` 返回 undefined，调用方常常 `if (!x) return` 就吞了）。
 * 所以两者都在构造时挂 `world.onEntityDestroyed`，并各自提供 `dispose()` 解绑。
 *
 * 台账不拥有实体：`clear()` / `dispose()` 只清表，不销毁实体。
 */

import type { Entity } from './entity.js';
import type { World } from './world.js';

/**
 * 业务键 → 实体（双向）。
 *
 * 键是业务概念：玩法的编号（`serial`）、关卡道具的 `id`、集装箱的槽位号。
 * 为什么不用实体句柄当键：句柄带版本位、而且会被回收复用，一旦写进玩法字段，
 * 跨世界重放与阵型槽位就会错位（见产品 `Spec.serial` 的注释）。
 */
export class EntityTable<K = number> {
  private readonly byKey = new Map<K, Entity>();
  private readonly keyByEntity = new Map<Entity, K>();
  private readonly unsubscribe: () => void;

  constructor(world: World) {
    this.unsubscribe = world.onEntityDestroyed((entity) => this.dropEntity(entity));
  }

  get size(): number {
    return this.byKey.size;
  }

  get(key: K): Entity | undefined {
    return this.byKey.get(key);
  }

  has(key: K): boolean {
    return this.byKey.has(key);
  }

  keyOf(entity: Entity): K | undefined {
    return this.keyByEntity.get(entity);
  }

  /**
   * 登记。同键覆盖、同实体换键都允许：旧的反向项会被摘掉，不留悬挂。
   * 只写台账，不动实体（要销毁旧实体是调用方的事——台账没有这个权力）。
   */
  set(key: K, entity: Entity): void {
    const previous = this.byKey.get(key);
    if (previous !== undefined && previous !== entity) this.keyByEntity.delete(previous);
    const previousKey = this.keyByEntity.get(entity);
    if (previousKey !== undefined && previousKey !== key) this.byKey.delete(previousKey);
    this.byKey.set(key, entity);
    this.keyByEntity.set(entity, key);
  }

  delete(key: K): boolean {
    const entity = this.byKey.get(key);
    if (entity === undefined) return false;
    this.byKey.delete(key);
    this.keyByEntity.delete(entity);
    return true;
  }

  keys(): IterableIterator<K> {
    return this.byKey.keys();
  }

  values(): IterableIterator<Entity> {
    return this.byKey.values();
  }

  /** 只清表，不销毁实体。 */
  clear(): void {
    this.byKey.clear();
    this.keyByEntity.clear();
  }

  /** 解绑销毁钩子并清表（换局/卸载时调；之后这张表不再跟随世界）。 */
  dispose(): void {
    this.unsubscribe();
    this.clear();
  }

  private dropEntity(entity: Entity): void {
    if (!this.keyByEntity.has(entity)) return;
    const key = this.keyByEntity.get(entity) as K;
    this.keyByEntity.delete(entity);
    this.byKey.delete(key);
  }
}

/**
 * 出生顺序队列（FIFO），附带"超上限丢最旧"的策略。
 *
 * 典型用法是场上限：场上残渣最多 6 摊、石屑最多 60 片、碎片最多 N 片。
 * 判据必须是**出生顺序**而不是句柄或组件值——句柄会被回收，组件值可能相同。
 *
 * `evictOldest` 会直接 `world.destroy`，因此只能在**遍历之外**调用
 * （和 `world.destroy` 同一条纪律）；它和队列自身的销毁钩子是幂等的：
 * 先出队再销毁，钩子找不到就什么都不做。
 */
export class EntityQueue {
  private readonly list: Entity[] = [];
  private readonly unsubscribe: () => void;

  constructor(private readonly world: World) {
    this.unsubscribe = world.onEntityDestroyed((entity) => this.remove(entity));
  }

  get size(): number {
    return this.list.length;
  }

  /** 只读视图：顺序即出生顺序（表现层要遍历时直接读，不要复制）。 */
  values(): readonly Entity[] {
    return this.list;
  }

  peek(): Entity | undefined {
    return this.list[0];
  }

  push(entity: Entity): void {
    this.list.push(entity);
  }

  shift(): Entity | undefined {
    return this.list.shift();
  }

  remove(entity: Entity): boolean {
    const at = this.list.indexOf(entity);
    if (at < 0) return false;
    this.list.splice(at, 1);
    return true;
  }

  /** 超出上限时丢掉最旧的若干个并销毁，返回被销毁的数量。 */
  evictOldest(limit: number): number {
    const cap = Math.max(0, limit);
    let evicted = 0;
    while (this.list.length > cap) {
      const oldest = this.list.shift();
      if (oldest === undefined) break;
      if (!this.world.isAlive(oldest)) continue;
      this.world.destroy(oldest);
      evicted += 1;
    }
    return evicted;
  }

  /** 只清队列，不销毁实体。 */
  clear(): void {
    this.list.length = 0;
  }

  /** 解绑销毁钩子并清队列（换局/卸载时调）。 */
  dispose(): void {
    this.unsubscribe();
    this.clear();
  }
}

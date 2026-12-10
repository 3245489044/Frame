/**
 * World：实体管理器 + 系统调度之上的一切状态。
 *
 * 与 C# 侧 `ECS.Core.EntityManager` / `EcsWorld` 的对应关系：
 *
 * | C# | 这里 | 差异的原因 |
 * |---|---|---|
 * | `EntityManager.AddComponent` 在写锁内立刻迁移 archetype | `World.add/remove` 同样立刻迁移 | 单线程，没有写锁需求 |
 * | `ReaderWriterLockSlim` 保护并发读写 | 无锁 | JS 单线程；并发交给 Worker，不共享 World |
 * | `ArchetypeManager` + `_entityArchetype` 字典 | 三张定长索引表（archetype/chunk/row） | 避免每实体一次字典查找 |
 * | 版本表落在 `IECSStorage`（可持久化） | 内存 `Uint32Array` | 本引擎不落盘实体表 |
 * | 遍历中改结构由写锁串行化，语义上允许 | `chunks()` 期间改结构直接抛错，走 `commands` | 否则 swap-remove 会把正在遍历的行挪走 |
 *
 * 结构变更（加/删组件、创建/销毁实体）会移动实体所在的 chunk 行，
 * 因此遍历期间必须只写数据、不改结构；需要改结构时投递到 `world.commands`，
 * 由调度器在系统之间 `flush()`。这是 C# 写锁在单线程引擎里的等价物。
 */

import { Archetype } from './archetype.js';
import type {
  AnyComponentType,
  NumSchema,
  NumericComponentType,
  NumericValue,
  ObjectComponentType,
} from './component.js';
import { componentById } from './component.js';
import {
  NULL_ENTITY,
  entityIndex,
  entityVersion,
  makeEntity,
  nextVersion,
  type Entity,
} from './entity.js';
import { EMPTY_SIGNATURE, Signature } from './signature.js';
import type { Chunk } from './chunk.js';
import { Query1, Query2, Query3, QueryBase } from './query.js';
import { ResourceStore } from './resources.js';

/** 组件初值载体：`spawn(withValue(Health, { hp: 50 }), ...)`。 */
export interface ComponentSpec {
  readonly type: AnyComponentType;
  readonly value: unknown;
}

export function withValue<T extends object>(type: ObjectComponentType<T>, value: T): ComponentSpec;
export function withValue<S extends NumSchema>(
  type: NumericComponentType<S>,
  value: NumericValue<S>,
): ComponentSpec;
export function withValue(type: AnyComponentType, value: unknown): ComponentSpec {
  return { type, value };
}

function isSpec(value: AnyComponentType | ComponentSpec): value is ComponentSpec {
  return 'type' in (value as ComponentSpec);
}

type Constructor = new (
  world: World,
  match: () => readonly Archetype[],
  types: readonly AnyComponentType[],
) => QueryBase;

function growI32(array: Int32Array, size: number): Int32Array {
  if (array.length >= size) return array;
  let capacity = array.length || 256;
  while (capacity < size) capacity *= 2;
  const next = new Int32Array(capacity);
  next.set(array);
  return next;
}

function growU32(array: Uint32Array, size: number): Uint32Array {
  if (array.length >= size) return array;
  let capacity = array.length || 256;
  while (capacity < size) capacity *= 2;
  const next = new Uint32Array(capacity);
  next.set(array);
  return next;
}

export interface WorldStats {
  readonly entities: number;
  readonly archetypes: number;
  readonly chunks: number;
  readonly slots: number;
  readonly recycled: number;
  readonly queryCache: number;
}

export class World {
  private readonly archetypeByKey = new Map<string, Archetype>();
  private readonly archetypeList: Archetype[] = [];
  private readonly archetypeOrder = new Map<Archetype, number>();
  private readonly queryCache = new Map<string, readonly Archetype[]>();
  private readonly viewCache = new Map<string, QueryBase>();
  private readonly emptyArchetype: Archetype;

  private locationsArchetype: Int32Array = new Int32Array(256).fill(-1);
  private locationsChunk: Int32Array = new Int32Array(256);
  private locationsRow: Int32Array = new Int32Array(256);
  private versions: Uint32Array = new Uint32Array(256);
  private readonly freeSlots: number[] = [];
  private nextSlot = 0;
  private liveCount = 0;

  private iterating = 0;
  /** 正在执行 `onEntityDestroyed` 钩子的层数：钩子里世界还是"活着"的，但不许改结构。 */
  private destroyNotifying = 0;

  private readonly createdHooks: Array<(entity: Entity) => void> = [];
  private readonly destroyedHooks: Array<(entity: Entity) => void> = [];
  private readonly addedHooks = new Map<number, Set<(entity: Entity) => void>>();
  private readonly removedHooks = new Map<number, Set<(entity: Entity) => void>>();

  /** 延迟结构变更队列；遍历中唯一允许的改结构方式。 */
  readonly commands: CommandBuffer;

  /** 世界级单例（配置、时钟、随机源、空间索引）；不属于任何实体。 */
  readonly resources = new ResourceStore();

  constructor() {
    this.commands = new CommandBuffer(this);
    this.emptyArchetype = this.archetypeFor(EMPTY_SIGNATURE);
  }

  // ── 查询入口 ────────────────────────────────────────────────────────────

  query<A extends object>(a: ObjectComponentType<A>): Query1<A>;
  query<A extends object, B extends object>(
    a: ObjectComponentType<A>,
    b: ObjectComponentType<B>,
  ): Query2<A, B>;
  query<A extends object, B extends object, C extends object>(
    a: ObjectComponentType<A>,
    b: ObjectComponentType<B>,
    c: ObjectComponentType<C>,
  ): Query3<A, B, C>;
  query(...types: AnyComponentType[]): QueryBase {
    const match = this.matcher(types, null, null);
    const ctor = [Query1, Query2, Query3][types.length - 1] as Constructor | undefined;
    if (!ctor) throw new Error(`query 支持 1..3 个组件类型，收到 ${types.length} 个`);
    return new ctor(this, match, types);
  }

  /** 复杂的 All/Any/None 组合用构建器；`each` 的逐类型泛型这里没有，走 `chunks`。 */
  queryBuilder(): QueryBuilder {
    return new QueryBuilder(this);
  }

  /**
   * 复用的查询视图：按"组件集合"缓存同一个 `QueryBase` 实例。
   *
   * 系统每帧都要查同一批组件，`world.query(...)` 每次都会新建 `QueryBase` 和一个
   * `matcher` 闭包——闭包又去撞 `match()` 的签名缓存，等于每帧多两次分配。
   * 这里按"排序后的组件 id 串"缓存实例，系统可以把它当常量持有（`this.moving = world.view([...])`）。
   *
   * 条件用**集合**语义：`[Pos, Vel]` 与 `[Vel, Pos]` 命中同一个视图，调用方不必关心顺序；
   * 新 archetype 出现时 `match()` 自己会重建列表，缓存的 `QueryBase` 不需要失效。
   */
  view(all: readonly AnyComponentType[], none: readonly AnyComponentType[] = []): QueryBase {
    if (all.length === 0) {
      throw new Error('view 至少需要一个 all 条件（要遍历全部实体请直接用 archetypes()）');
    }
    const key = viewKey(all, none);
    let query = this.viewCache.get(key);
    if (!query) {
      query = new QueryBase(this, this.matcher(all, null, none.length > 0 ? none : null));
      this.viewCache.set(key, query);
    }
    return query;
  }

  /** 已缓存的查询视图数量（诊断用）。 */
  get viewCount(): number {
    return this.viewCache.size;
  }

  // ── 实体生命周期 ────────────────────────────────────────────────────────

  create(): Entity {
    this.assertStructuralChange('create');
    const entity = this.allocateSlot();
    this.placeInEmpty(entity);
    this.notifyCreated(entity);
    return entity;
  }

  /** 一次性建到目标签名：不会经历"空 archetype → 逐个加组件"的中间迁移。 */
  spawn(...components: Array<AnyComponentType | ComponentSpec>): Entity {
    this.assertStructuralChange('spawn');
    const types: AnyComponentType[] = [];
    const values = new Map<number, unknown>();
    for (const item of components) {
      const spec = isSpec(item) ? item : null;
      const type = spec ? spec.type : (item as AnyComponentType);
      if (types.includes(type)) throw new Error(`spawn 收到重复组件: ${type.name}`);
      types.push(type);
      if (spec) values.set(type.id, spec.value);
    }
    const entity = this.allocateSlot();
    const target = this.archetypeFor(new Signature(types.map((type) => type.id)), types);
    const { chunk, row } = target.addRow(entity);
    for (const type of types) this.writeComponent(target.chunkAt(chunk), row, type, values.get(type.id));
    this.setLocation(entityIndex(entity), target, chunk, row);
    this.liveCount++;
    this.notifyCreated(entity);
    for (const type of types) this.notifyAdded(entity, type.id);
    return entity;
  }

  /**
   * 销毁实体。
   *
   * `onEntityDestroyed` 在**摘行之前**通知：表现层拆模型时常常需要最后一份组件值
   * （`Pose.pos` 决定碎屑从哪来、`Spec` 决定用哪种特效），摘完再通知就只能拿到一个
   * 已经读不出组件的句柄。代价是钩子执行期间世界仍是"实体活着"的状态，所以钩子里
   * 禁止任何同步结构变更（加删组件、spawn、destroy）——需要就投 `world.commands`。
   */
  destroy(entity: Entity): boolean {
    this.assertStructuralChange('destroy');
    if (!this.isAlive(entity)) return false;
    this.destroyNotifying++;
    try {
      this.notifyDestroyed(entity);
    } finally {
      this.destroyNotifying--;
    }
    const index = entityIndex(entity);
    const archetype = this.archetypeList[this.locationsArchetype[index]];
    const chunkIndex = this.locationsChunk[index];
    const row = this.locationsRow[index];
    const moved = archetype.removeRow(chunkIndex, row);
    if (moved !== NULL_ENTITY) {
      this.setLocation(entityIndex(moved), archetype, chunkIndex, row);
    }
    this.locationsArchetype[index] = -1;
    this.locationsChunk[index] = 0;
    this.locationsRow[index] = 0;
    this.versions[index] = nextVersion(this.versions[index]);
    this.freeSlots.push(index);
    this.liveCount--;
    return true;
  }

  clear(): void {
    this.assertStructuralChange('clear');
    const all: Entity[] = [];
    for (const archetype of this.archetypeList) {
      archetype.forEachLiveChunk((chunk) => {
        for (let row = 0; row < chunk.count; row++) all.push(chunk.entities[row]);
      });
    }
    for (const entity of all) this.destroy(entity);
    this.commands.clear();
  }

  // ── 组件读写 ────────────────────────────────────────────────────────────

  has(entity: Entity, type: AnyComponentType): boolean {
    if (!this.isAlive(entity)) return false;
    return this.signatureOf(entity).has(type.id);
  }

  add<T extends object>(entity: Entity, type: ObjectComponentType<T>, value?: T): void;
  add<S extends NumSchema>(
    entity: Entity,
    type: NumericComponentType<S>,
    value?: NumericValue<S>,
  ): void;
  add(entity: Entity, type: AnyComponentType, value?: unknown): void;
  add(entity: Entity, type: AnyComponentType, value?: unknown): void {
    this.assertStructuralChange(`add(${type.name})`);
    this.requireAlive(entity);
    const current = this.signatureOf(entity);
    if (current.has(type.id)) throw new Error(`实体已拥有组件 ${type.name}`);
    this.moveTo(entity, current.with(type.id), (chunk, row) => {
      this.writeComponent(chunk, row, type, value);
    });
    this.notifyAdded(entity, type.id);
  }

  remove(entity: Entity, type: AnyComponentType): void {
    this.assertStructuralChange(`remove(${type.name})`);
    this.requireAlive(entity);
    const current = this.signatureOf(entity);
    if (!current.has(type.id)) return;
    this.moveTo(entity, current.without(type.id));
    this.notifyRemoved(entity, type.id);
  }

  get<T extends object>(entity: Entity, type: ObjectComponentType<T>): T {
    this.requireAlive(entity);
    const chunk = this.chunkOf(entity);
    if (!chunk.hasColumn(type.id)) {
      throw new Error(`实体缺少组件 ${type.name}（先 has/tryGet 再取）`);
    }
    return chunk.objectAt<T>(type.id, this.rowOf(entity));
  }

  tryGet<T extends object>(entity: Entity, type: ObjectComponentType<T>): T | undefined {
    if (!this.isAlive(entity)) return undefined;
    const chunk = this.chunkOf(entity);
    if (!chunk.hasColumn(type.id)) return undefined;
    return chunk.objectAt<T>(type.id, this.rowOf(entity));
  }

  set<T extends object>(entity: Entity, type: ObjectComponentType<T>, value: T): void {
    this.requireAlive(entity);
    const chunk = this.chunkOf(entity);
    if (!chunk.hasColumn(type.id)) throw new Error(`实体缺少组件 ${type.name}`);
    chunk.setObjectAt(type.id, this.rowOf(entity), value);
  }

  /** 数值组件取一个字段（热路径上更推荐 query(...).chunks 拿整列）。 */
  num<S extends NumSchema>(
    entity: Entity,
    type: NumericComponentType<S>,
    field: keyof S & string,
  ): number {
    this.requireAlive(entity);
    const chunk = this.chunkOf(entity);
    if (!chunk.hasColumn(type.id)) throw new Error(`实体缺少组件 ${type.name}`);
    return chunk.numericField(type.id, field)[this.rowOf(entity)];
  }

  setNum<S extends NumSchema>(
    entity: Entity,
    type: NumericComponentType<S>,
    field: keyof S & string,
    value: number,
  ): void {
    this.requireAlive(entity);
    const chunk = this.chunkOf(entity);
    if (!chunk.hasColumn(type.id)) throw new Error(`实体缺少组件 ${type.name}`);
    chunk.numericField(type.id, field)[this.rowOf(entity)] = value;
  }

  // ── 判定与诊断 ──────────────────────────────────────────────────────────

  isAlive(entity: Entity): boolean {
    if (!Number.isInteger(entity) || entity < 0) return false;
    const index = entityIndex(entity);
    if (index >= this.versions.length) return false;
    return this.locationsArchetype[index] >= 0 && this.versions[index] === entityVersion(entity);
  }

  get entityCount(): number {
    return this.liveCount;
  }

  signatureOf(entity: Entity): Signature {
    this.requireAlive(entity);
    return this.archetypeList[this.locationsArchetype[entityIndex(entity)]].signature;
  }

  archetypes(): readonly Archetype[] {
    return this.archetypeList;
  }

  stats(): WorldStats {
    let chunks = 0;
    for (const archetype of this.archetypeList) chunks += archetype.chunkCount;
    return {
      entities: this.liveCount,
      archetypes: this.archetypeList.length,
      chunks,
      slots: this.nextSlot,
      recycled: this.freeSlots.length,
      queryCache: this.queryCache.size,
    };
  }

  // ── 钩子 ────────────────────────────────────────────────────────────────

  onEntityCreated(hook: (entity: Entity) => void): () => void {
    this.createdHooks.push(hook);
    return () => removeFrom(this.createdHooks, hook);
  }

  onEntityDestroyed(hook: (entity: Entity) => void): () => void {
    this.destroyedHooks.push(hook);
    return () => removeFrom(this.destroyedHooks, hook);
  }

  onComponentAdded(type: AnyComponentType, hook: (entity: Entity) => void): () => void {
    return addToHookMap(this.addedHooks, type.id, hook);
  }

  onComponentRemoved(type: AnyComponentType, hook: (entity: Entity) => void): () => void {
    return addToHookMap(this.removedHooks, type.id, hook);
  }

  // ── 遍历安全 ────────────────────────────────────────────────────────────

  /** 由 Query 内部调用：标记"正在遍历"，期间禁止结构变更。 */
  beginIteration(): void {
    this.iterating++;
  }

  endIteration(): void {
    if (this.iterating > 0) this.iterating--;
  }

  get isIterating(): boolean {
    return this.iterating > 0;
  }

  /** 应用延迟结构变更；调度器在每个系统之后调用，也可手动调。 */
  flush(): void {
    this.commands.flush();
  }

  // ── 查询匹配 ────────────────────────────────────────────────────────────

  /**
   * 找出满足 `all ⊇ 全部、any 至少一个、none 一个都不含` 的 archetype。
   * 结果按 archetype 创建顺序排列并缓存——顺序稳定，重放/回放才能逐帧一致。
   */
  match(all: Signature, any: Signature | null, none: Signature | null): readonly Archetype[] {
    const key = `${all.key}|${any ? any.key : ''}|${none ? none.key : ''}`;
    const cached = this.queryCache.get(key);
    if (cached) return cached;
    const result: Archetype[] = [];
    for (const archetype of this.archetypeList) {
      const signature = archetype.signature;
      if (!all.isSubsetOf(signature)) continue;
      if (any && !any.intersects(signature)) continue;
      if (none && none.intersects(signature)) continue;
      result.push(archetype);
    }
    this.queryCache.set(key, result);
    return result;
  }

  matcher(
    all: readonly AnyComponentType[],
    any: readonly AnyComponentType[] | null,
    none: readonly AnyComponentType[] | null,
  ): () => readonly Archetype[] {
    const allSignature = new Signature(all.map((type) => type.id));
    const anySignature = any && any.length > 0 ? new Signature(any.map((type) => type.id)) : null;
    const noneSignature = none && none.length > 0 ? new Signature(none.map((type) => type.id)) : null;
    return () => this.match(allSignature, anySignature, noneSignature);
  }

  // ── 内部实现 ────────────────────────────────────────────────────────────

  private allocateSlot(): Entity {
    const index = this.freeSlots.length > 0 ? this.freeSlots.pop()! : this.nextSlot++;
    this.ensureSlot(index);
    return makeEntity(index, this.versions[index]);
  }

  private ensureSlot(index: number): void {
    const need = index + 1;
    this.locationsArchetype = growI32(this.locationsArchetype, need);
    this.locationsChunk = growI32(this.locationsChunk, need);
    this.locationsRow = growI32(this.locationsRow, need);
    this.versions = growU32(this.versions, need);
  }

  private placeInEmpty(entity: Entity): void {
    const { chunk, row } = this.emptyArchetype.addRow(entity);
    this.setLocation(entityIndex(entity), this.emptyArchetype, chunk, row);
    this.liveCount++;
  }

  /** 把实体从当前 archetype 搬到目标签名；可选在目标行写入新组件。 */
  private moveTo(
    entity: Entity,
    targetSignature: Signature,
    write?: (chunk: Chunk, row: number) => void,
  ): void {
    const index = entityIndex(entity);
    const source = this.archetypeList[this.locationsArchetype[index]];
    const sourceChunkIndex = this.locationsChunk[index];
    const sourceRow = this.locationsRow[index];
    const target = this.archetypeFor(targetSignature);
    const { chunk: targetChunkIndex, row: targetRow } = target.addRow(entity);
    const targetChunk = target.chunkAt(targetChunkIndex);
    targetChunk.copyRowFrom(source.chunkAt(sourceChunkIndex), sourceRow, targetRow);
    if (write) write(targetChunk, targetRow);
    const moved = source.removeRow(sourceChunkIndex, sourceRow);
    if (moved !== NULL_ENTITY) {
      this.setLocation(entityIndex(moved), source, sourceChunkIndex, sourceRow);
    }
    this.setLocation(index, target, targetChunkIndex, targetRow);
  }

  private writeComponent(chunk: Chunk, row: number, type: AnyComponentType, value: unknown): void {
    if (type.kind === 'object') {
      const instance = value === undefined ? (type as ObjectComponentType<object>).create() : value;
      chunk.setObjectAt(type.id, row, instance);
      return;
    }
    if (value === undefined) return; // 数值列默认 0
    const record = value as Record<string, number>;
    for (const field of Object.keys((type as NumericComponentType).schema)) {
      const number = record[field];
      if (number === undefined) continue;
      chunk.numericField(type.id, field)[row] = number;
    }
  }

  private archetypeFor(signature: Signature, types?: readonly AnyComponentType[]): Archetype {
    const key = signature.key;
    const existing = this.archetypeByKey.get(key);
    if (existing) return existing;
    const resolved = types ?? this.resolveTypes(signature);
    const archetype = new Archetype(signature, resolved);
    this.archetypeByKey.set(key, archetype);
    this.archetypeOrder.set(archetype, this.archetypeList.length);
    this.archetypeList.push(archetype);
    // 新 archetype 可能命中任何已有查询：缓存整体作废（量小，重建成本可忽略）。
    this.queryCache.clear();
    return archetype;
  }

  private readonly typeRegistry = new Map<number, AnyComponentType>();

  /** 由签名 id 反查组件类型；类型必须先被 `define*` 定义过。 */
  private resolveTypes(signature: Signature): AnyComponentType[] {
    const types: AnyComponentType[] = [];
    for (const id of signature.ids) {
      const type = this.typeRegistry.get(id) ?? componentById(id);
      if (!type) throw new Error(`未注册的组件 id: ${id}（先用 defineObject/defineNumeric 定义）`);
      this.typeRegistry.set(id, type);
      types.push(type);
    }
    return types;
  }

  private chunkOf(entity: Entity): Chunk {
    const index = entityIndex(entity);
    const archetype = this.archetypeList[this.locationsArchetype[index]];
    return archetype.chunkAt(this.locationsChunk[index]);
  }

  private rowOf(entity: Entity): number {
    return this.locationsRow[entityIndex(entity)];
  }

  private setLocation(index: number, archetype: Archetype, chunk: number, row: number): void {
    this.ensureSlot(index);
    this.locationsArchetype[index] = this.archetypeOrder.get(archetype)!;
    this.locationsChunk[index] = chunk;
    this.locationsRow[index] = row;
  }

  private requireAlive(entity: Entity): void {
    if (!this.isAlive(entity)) {
      throw new Error(`实体句柄无效或已销毁: ${entity}（index=${entityIndex(entity)}）`);
    }
  }

  private assertStructuralChange(operation: string): void {
    if (this.destroyNotifying > 0) {
      throw new Error(
        `${operation} 不能在 onEntityDestroyed 钩子里同步执行（此时实体还没摘行，迁移会让销毁指向错行）。` +
          '请改用 world.commands.* 投递，钩子返回后统一结算。',
      );
    }
    if (this.iterating > 0) {
      throw new Error(
        `${operation} 不能在查询遍历中执行（swap-remove 会挪走正在遍历的行）。` +
          '请改用 world.commands.* 投递，遍历结束后由调度器 flush。',
      );
    }
  }

  private notifyCreated(entity: Entity): void {
    for (const hook of this.createdHooks) hook(entity);
  }

  private notifyDestroyed(entity: Entity): void {
    for (const hook of this.destroyedHooks) hook(entity);
  }

  private notifyAdded(entity: Entity, typeId: number): void {
    const hooks = this.addedHooks.get(typeId);
    if (!hooks) return;
    for (const hook of hooks) hook(entity);
  }

  private notifyRemoved(entity: Entity, typeId: number): void {
    const hooks = this.removedHooks.get(typeId);
    if (!hooks) return;
    for (const hook of hooks) hook(entity);
  }
}

function removeFrom<T>(list: T[], item: T): void {
  const index = list.indexOf(item);
  if (index >= 0) list.splice(index, 1);
}

/** 视图缓存键：id 排序后拼接，保证 `[A,B]` 与 `[B,A]` 是同一个键。 */
function viewKey(all: readonly AnyComponentType[], none: readonly AnyComponentType[]): string {
  const ids = all.map((type) => type.id).sort((a, b) => a - b);
  const key = ids.join(',');
  if (none.length === 0) return key;
  const excluded = none.map((type) => type.id).sort((a, b) => a - b);
  return `${key}|${excluded.join(',')}`;
}

function addToHookMap(
  map: Map<number, Set<(entity: Entity) => void>>,
  id: number,
  hook: (entity: Entity) => void,
): () => void {
  let set = map.get(id);
  if (!set) {
    set = new Set();
    map.set(id, set);
  }
  set.add(hook);
  return () => set!.delete(hook);
}

/** 延迟结构变更队列：遍历中唯一允许的改结构方式。 */
export class CommandBuffer {
  private ops: Array<() => void> = [];

  constructor(private readonly world: World) {}

  spawn(...components: Array<AnyComponentType | ComponentSpec>): void {
    this.ops.push(() => {
      this.world.spawn(...components);
    });
  }

  destroy(entity: Entity): void {
    this.ops.push(() => {
      this.world.destroy(entity);
    });
  }

  add(entity: Entity, type: AnyComponentType, value?: unknown): void {
    this.ops.push(() => {
      this.world.add(entity, type, value);
    });
  }

  remove(entity: Entity, type: AnyComponentType): void {
    this.ops.push(() => {
      this.world.remove(entity, type);
    });
  }

  get size(): number {
    return this.ops.length;
  }

  flush(): void {
    if (this.ops.length === 0) return;
    if (this.world.isIterating) {
      throw new Error('flush 不能在查询遍历中调用');
    }
    // 执行期间可能继续投递（例如销毁钩子里再销毁别的实体），循环到空为止。
    let guard = 0;
    while (this.ops.length > 0) {
      const batch = this.ops;
      this.ops = [];
      for (const op of batch) op();
      if (++guard > 64) throw new Error('CommandBuffer.flush 收敛失败：钩子持续投递新指令');
    }
  }

  clear(): void {
    this.ops = [];
  }
}

/** All/Any/None 构建器，对应 C# 的 `EntityQueryBuilder.Builder`。 */
export class QueryBuilder {
  private readonly all: AnyComponentType[] = [];
  private readonly any: AnyComponentType[] = [];
  private readonly none: AnyComponentType[] = [];

  constructor(private readonly world: World) {}

  withAll(...types: AnyComponentType[]): this {
    this.all.push(...types);
    return this;
  }

  withAny(...types: AnyComponentType[]): this {
    this.any.push(...types);
    return this;
  }

  withNone(...types: AnyComponentType[]): this {
    this.none.push(...types);
    return this;
  }

  build(): QueryBase {
    if (this.all.length === 0) throw new Error('QueryBuilder 至少要有一个 withAll 条件');
    return new QueryBase(this.world, this.world.matcher(this.all, this.any, this.none));
  }
}

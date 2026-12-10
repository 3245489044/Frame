/**
 * 查询：把"匹配哪些 archetype"与"怎么遍历"分开。
 *
 * 对应 C# 侧的 `EntityQueryBuilder` + `ArchetypeQueryResult` + `ChunkAccessor`：
 * - `match` 返回 archetype 列表（World 里缓存，新 archetype 出现才重建）；
 * - 遍历按 `archetype 创建顺序 → chunk 顺序 → 行号`，因此顺序稳定、可重放；
 * - `chunks()` 给整列（对象列 / TypedArray 列），`each()` 给逐实体的对象引用。
 *
 * 与 C# 的差异：C# 的 `ref struct ChunkAccessor<T>` 靠 `ref` 返回结构体引用，
 * TS 里对象组件返回的是对象本身（引用语义天然等价）；数值组件返回 TypedArray，
 * 按下标读写与 `Span<T>[i]` 等价，但没有越界检查以外的额外开销。
 */

import type { Archetype } from './archetype.js';
import type { AnyComponentType, NumSchema, NumericComponentType, ObjectComponentType } from './component.js';
import type { Chunk, NumericArray } from './chunk.js';
import { NULL_ENTITY, type Entity } from './entity.js';
import type { World } from './world.js';

/** 一个 chunk 的访问视图：绑定后复用，避免每次遍历分配包装对象。 */
export class ChunkView {
  private chunk: Chunk | null = null;

  bind(chunk: Chunk): this {
    this.chunk = chunk;
    return this;
  }

  get count(): number {
    return this.require().count;
  }

  /** 实体句柄列（有效范围 0..count-1）。 */
  get entities(): Int32Array {
    return this.require().entities;
  }

  entityAt(row: number): Entity {
    return this.require().entities[row];
  }

  /** 对象组件的整列；长度恒为 64，有效范围 0..count-1。 */
  obj<T extends object>(type: ObjectComponentType<T>): readonly T[] {
    return this.require().objectColumn<T>(type.id);
  }

  /** 数值组件的字段列，热循环里直接按下标读写。 */
  num(type: NumericComponentType<NumSchema>, field: string): NumericArray {
    return this.require().numericField(type.id, field);
  }

  has(type: AnyComponentType): boolean {
    return this.require().hasColumn(type.id);
  }

  private require(): Chunk {
    if (!this.chunk) throw new Error('ChunkView 未 bind：只能在 chunks 回调内使用');
    return this.chunk;
  }
}

export class QueryBase {
  private readonly view = new ChunkView();

  constructor(
    protected readonly world: World,
    private readonly matcher: () => readonly Archetype[],
  ) {}

  /** 命中的 archetype 数量（诊断用）。 */
  get archetypeCount(): number {
    return this.matcher().length;
  }

  /** 命中实体数；O(archetype 数)，不遍历行。 */
  get count(): number {
    let total = 0;
    for (const archetype of this.matcher()) total += archetype.count;
    return total;
  }

  get isEmpty(): boolean {
    return this.count === 0;
  }

  /**
   * 按 chunk 遍历。回调里**不许**做结构变更（加/删组件、销毁实体），
   * 需要改结构就投 `world.commands`——这个限制与 C# 遍历时的写锁语义对应。
   */
  chunks(visit: (view: ChunkView, archetype: Archetype) => void): void {
    this.world.beginIteration();
    try {
      for (const archetype of this.matcher()) {
        archetype.forEachLiveChunk((chunk) => {
          visit(this.view.bind(chunk), archetype);
        });
      }
    } finally {
      this.world.endIteration();
    }
  }

  /** 收集实体句柄（会分配数组；逐帧热路径请用 chunks）。 */
  entities(): Entity[] {
    const result: Entity[] = [];
    this.chunks((view) => {
      for (let row = 0; row < view.count; row++) result.push(view.entityAt(row));
    });
    return result;
  }

  forEachEntity(visit: (entity: Entity) => void): void {
    this.chunks((view) => {
      for (let row = 0; row < view.count; row++) visit(view.entityAt(row));
    });
  }

  /**
   * 第一个匹配实体；没有则 `NULL_ENTITY`。
   * 单例查找（玩家、当前关卡）用它，不要用 `entities()[0]` 白白分配一个数组。
   */
  firstEntity(): Entity {
    let found: Entity = NULL_ENTITY;
    this.chunks((view) => {
      if (found !== NULL_ENTITY || view.count === 0) return;
      found = view.entityAt(0);
    });
    return found;
  }
}

export class Query1<A extends object> extends QueryBase {
  private readonly typeA: ObjectComponentType<A>;

  constructor(world: World, matcher: () => readonly Archetype[], types: readonly AnyComponentType[]) {
    super(world, matcher);
    this.typeA = types[0] as ObjectComponentType<A>;
  }

  each(visit: (entity: Entity, a: A) => void): void {
    const typeA = this.typeA;
    this.chunks((view) => {
      const column = view.obj(typeA);
      for (let row = 0; row < view.count; row++) visit(view.entityAt(row), column[row]);
    });
  }

  first(): { readonly entity: Entity; readonly a: A } | null {
    const typeA = this.typeA;
    let found: { entity: Entity; a: A } | null = null;
    this.chunks((view) => {
      if (found !== null || view.count === 0) return;
      found = { entity: view.entityAt(0), a: view.obj(typeA)[0] };
    });
    return found;
  }
}

export class Query2<A extends object, B extends object> extends QueryBase {
  private readonly typeA: ObjectComponentType<A>;
  private readonly typeB: ObjectComponentType<B>;

  constructor(world: World, matcher: () => readonly Archetype[], types: readonly AnyComponentType[]) {
    super(world, matcher);
    this.typeA = types[0] as ObjectComponentType<A>;
    this.typeB = types[1] as ObjectComponentType<B>;
  }

  each(visit: (entity: Entity, a: A, b: B) => void): void {
    const typeA = this.typeA;
    const typeB = this.typeB;
    this.chunks((view) => {
      const a = view.obj(typeA);
      const b = view.obj(typeB);
      for (let row = 0; row < view.count; row++) visit(view.entityAt(row), a[row], b[row]);
    });
  }

  first(): { readonly entity: Entity; readonly a: A; readonly b: B } | null {
    const typeA = this.typeA;
    const typeB = this.typeB;
    let found: { entity: Entity; a: A; b: B } | null = null;
    this.chunks((view) => {
      if (found !== null || view.count === 0) return;
      found = { entity: view.entityAt(0), a: view.obj(typeA)[0], b: view.obj(typeB)[0] };
    });
    return found;
  }
}

export class Query3<A extends object, B extends object, C extends object> extends QueryBase {
  private readonly typeA: ObjectComponentType<A>;
  private readonly typeB: ObjectComponentType<B>;
  private readonly typeC: ObjectComponentType<C>;

  constructor(world: World, matcher: () => readonly Archetype[], types: readonly AnyComponentType[]) {
    super(world, matcher);
    this.typeA = types[0] as ObjectComponentType<A>;
    this.typeB = types[1] as ObjectComponentType<B>;
    this.typeC = types[2] as ObjectComponentType<C>;
  }

  each(visit: (entity: Entity, a: A, b: B, c: C) => void): void {
    const typeA = this.typeA;
    const typeB = this.typeB;
    const typeC = this.typeC;
    this.chunks((view) => {
      const a = view.obj(typeA);
      const b = view.obj(typeB);
      const c = view.obj(typeC);
      for (let row = 0; row < view.count; row++) visit(view.entityAt(row), a[row], b[row], c[row]);
    });
  }

  first(): { readonly entity: Entity; readonly a: A; readonly b: B; readonly c: C } | null {
    const typeA = this.typeA;
    const typeB = this.typeB;
    const typeC = this.typeC;
    let found: { entity: Entity; a: A; b: B; c: C } | null = null;
    this.chunks((view) => {
      if (found !== null || view.count === 0) return;
      found = {
        entity: view.entityAt(0),
        a: view.obj(typeA)[0],
        b: view.obj(typeB)[0],
        c: view.obj(typeC)[0],
      };
    });
    return found;
  }
}

/**
 * Chunk：容量 64 的一小段实体存储，列式（SoA）布局。
 *
 * 与 C# 侧 `ECS.Core.Chunk` 一一对应：
 * - `entities[row]` 存实体句柄，`count` 是有效行数；
 * - 每个组件一列。对象组件一列引用，数值组件一列多字段 TypedArray；
 * - 删除用 swap-remove（把最后一行搬到被删位置），O(1)，不保序；
 * - 容量固定、满了再开新 chunk——和 C# 的 `Chunk.Capacity = 64` 同口径，
 *   这样 C#/TS 两边的内存形态、遍历粒度、缓存行为可以对照着看。
 *
 * 为什么要分 chunk 而不是每个 archetype 一个大数组：swap-remove 只要挪一行，
 * 而"实体数无上限"的连续数组在扩容时要整段复制。64 行 × 十几个组件的复制量很小。
 */

import type { AnyComponentType } from './component.js';
import { NULL_ENTITY, type Entity } from './entity.js';

export const CHUNK_CAPACITY = 64;

export type NumericArray = Float32Array | Float64Array | Int32Array;

interface ColumnBase {
  readonly type: AnyComponentType;
}

interface ObjectColumn extends ColumnBase {
  readonly kind: 'object';
  readonly values: unknown[];
}

interface NumericColumn extends ColumnBase {
  readonly kind: 'numeric';
  readonly fields: Record<string, NumericArray>;
}

type Column = ObjectColumn | NumericColumn;

function allocateArray(kind: 'f32' | 'f64' | 'i32'): NumericArray {
  switch (kind) {
    case 'f32':
      return new Float32Array(CHUNK_CAPACITY);
    case 'f64':
      return new Float64Array(CHUNK_CAPACITY);
    case 'i32':
      return new Int32Array(CHUNK_CAPACITY);
  }
}

export class Chunk {
  readonly entities: Int32Array = new Int32Array(CHUNK_CAPACITY);
  count = 0;
  private readonly columns = new Map<number, Column>();

  constructor(types: readonly AnyComponentType[]) {
    this.entities.fill(NULL_ENTITY);
    for (const type of types) {
      if (this.columns.has(type.id)) continue;
      this.columns.set(type.id, type.kind === 'object'
        ? { kind: 'object', type, values: new Array<unknown>(CHUNK_CAPACITY) }
        : { kind: 'numeric', type, fields: this.allocateNumeric(type) });
    }
  }

  private allocateNumeric(type: AnyComponentType): Record<string, NumericArray> {
    const fields: Record<string, NumericArray> = {};
    if (type.kind !== 'numeric') throw new Error(`组件 ${type.name} 不是数值组件`);
    for (const name of Object.keys(type.schema)) fields[name] = allocateArray(type.schema[name]);
    return fields;
  }

  get isFull(): boolean {
    return this.count >= CHUNK_CAPACITY;
  }

  get isEmpty(): boolean {
    return this.count === 0;
  }

  /** 追加一行，返回行号。调用方必须先确保本 chunk 未满。 */
  addRow(entity: Entity): number {
    if (this.count >= CHUNK_CAPACITY) throw new Error('Chunk 已满');
    const row = this.count++;
    this.entities[row] = entity;
    return row;
  }

  /**
   * swap-remove 一行，返回被挪到该位置的实体句柄（没有挪动则 NULL_ENTITY）。
   * 调用方负责用返回值修正"被挪实体"的 chunk/row 索引。
   *
   * 对象列在最后一行**一律**置空：删的正好是最后一行时不做这一步，那个组件对象
   * （可能是 Mesh、brain、Vector3）会被这个 chunk 一直强引用着，直到同名位置被新
   * 实体覆盖 —— 池子里实体换手频率低，等于静默泄漏。
   */
  removeRow(row: number): Entity {
    if (row < 0 || row >= this.count) throw new RangeError(`Chunk 行号越界: ${row}`);
    const last = this.count - 1;
    let moved: Entity = NULL_ENTITY;
    const swap = row !== last;
    for (const column of this.columns.values()) {
      if (column.kind === 'object') {
        if (swap) column.values[row] = column.values[last];
        column.values[last] = undefined;
      } else if (swap) {
        for (const field of Object.keys(column.fields)) {
          column.fields[field][row] = column.fields[field][last];
        }
      }
    }
    if (swap) {
      moved = this.entities[last];
      this.entities[row] = moved;
    }
    this.entities[last] = NULL_ENTITY;
    this.count = last;
    return moved;
  }

  /** 把源 chunk 的一整行搬进本 chunk 的 targetRow（用于 archetype 迁移）。 */
  copyRowFrom(source: Chunk, sourceRow: number, targetRow: number): void {
    for (const column of this.columns.values()) {
      const sourceColumn = source.columns.get(column.type.id);
      if (!sourceColumn) continue;
      if (column.kind === 'object') {
        column.values[targetRow] = (sourceColumn as ObjectColumn).values[sourceRow];
      } else {
        const sourceFields = (sourceColumn as NumericColumn).fields;
        for (const field of Object.keys(column.fields)) {
          const from = sourceFields[field];
          if (from) column.fields[field][targetRow] = from[sourceRow];
        }
      }
    }
  }

  objectAt<T extends object>(typeId: number, row: number): T {
    const column = this.columns.get(typeId);
    if (!column || column.kind !== 'object') {
      throw new Error(`Chunk 中没有对象组件列: ${typeId}`);
    }
    return column.values[row] as T;
  }

  setObjectAt(typeId: number, row: number, value: unknown): void {
    const column = this.columns.get(typeId);
    if (!column || column.kind !== 'object') {
      throw new Error(`Chunk 中没有对象组件列: ${typeId}`);
    }
    column.values[row] = value;
  }

  /** 对象组件的整列（长度恒为 CHUNK_CAPACITY，有效范围 0..count-1）。 */
  objectColumn<T extends object>(typeId: number): readonly T[] {
    const column = this.columns.get(typeId);
    if (!column || column.kind !== 'object') {
      throw new Error(`Chunk 中没有对象组件列: ${typeId}`);
    }
    return column.values as readonly T[];
  }

  /** 数值组件的某个字段列（同一个数组，热循环里按下标读写）。 */
  numericField(typeId: number, field: string): NumericArray {
    const column = this.columns.get(typeId);
    if (!column || column.kind !== 'numeric') {
      throw new Error(`Chunk 中没有数值组件列: ${typeId}`);
    }
    const values = column.fields[field];
    if (!values) throw new Error(`数值组件 ${column.type.name} 没有字段 ${field}`);
    return values;
  }

  hasColumn(typeId: number): boolean {
    return this.columns.has(typeId);
  }

  clear(): void {
    for (const column of this.columns.values()) {
      if (column.kind === 'object') {
        for (let i = 0; i < this.count; i++) column.values[i] = undefined;
      } else {
        for (const field of Object.keys(column.fields)) column.fields[field].fill(0);
      }
    }
    this.entities.fill(NULL_ENTITY);
    this.count = 0;
  }
}

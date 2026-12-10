/**
 * 组件类型定义。
 *
 * C# 侧组件是 `struct : IComponent`，靠 Span + 泛型在编译期定出列类型；
 * TS 没有值类型，所以这里把组件分成两类，各自对应 C# 的一种列：
 *
 * - **对象组件（object）**：一列 `T[]`，存引用。适合身上挂 THREE.Mesh / brain / animator
 *   这类"重"数据的组件，迁移期可以原样把现有 Enemy / Player 字段搬进来，零改写。
 * - **数值组件（numeric）**：一列多字段 TypedArray（Float32Array 等），真 SoA。
 *   等价于 C# 的 `Span<T>` 列，适合位置/速度/血量/寿命这类每帧全量扫描的标量；
 *   热循环里直接拿 `Float32Array` 按下标读写，没有属性访问开销。
 * - **标签（tag）**：schema 为空的数值组件，等价于 C# 的空 struct 组件，
 *   只参与 archetype 匹配，不占存储。
 *
 * 组件 id 在首次 `define*` 时按确定顺序分配（进程内单调递增），不依赖反射、
 * 不依赖持久化注册表。重复定义（含 Vite HMR 重新求值同一模块）返回同一个类型对象，
 * 不会让已有列失效——id 是唯一身份，类型对象只是个句柄。
 */

/** 数值字段的底层类型。f32 够用的就别用 f64——列宽直接决定缓存命中率。 */
export type NumFieldType = 'f32' | 'f64' | 'i32';

export type NumSchema = Readonly<Record<string, NumFieldType>>;

export type ComponentKind = 'object' | 'numeric';

export interface ComponentTypeBase {
  /** 进程内唯一、稳定的组件 id（同时是签名位与列 key）。 */
  readonly id: number;
  readonly name: string;
  readonly kind: ComponentKind;
}

export interface ObjectComponentType<T extends object = object> extends ComponentTypeBase {
  readonly kind: 'object';
  /** 新建一个默认实例；`spawn/add` 未给初值时调用。 */
  create(): T;
}

export interface NumericComponentType<S extends NumSchema = NumSchema> extends ComponentTypeBase {
  readonly kind: 'numeric';
  readonly schema: S;
}

/** 数值组件的初值：`{ hp: 100, max: 100 }`，缺省字段写 0。 */
export type NumericValue<S extends NumSchema> = { [K in keyof S]?: number };

export type AnyComponentType = ObjectComponentType<object> | NumericComponentType;

const byName = new Map<string, AnyComponentType>();
const byId: AnyComponentType[] = [];

function claim(kind: ComponentKind, name: string): { id: number; existing: AnyComponentType | undefined } {
  if (!name || typeof name !== 'string') throw new Error('组件名不能为空');
  const existing = byName.get(name);
  if (existing) {
    if (existing.kind !== kind) {
      throw new Error(`组件名重复且种类不同：${name}（已存在 ${existing.kind}）`);
    }
    return { id: existing.id, existing };
  }
  const id = byId.length;
  return { id, existing: undefined };
}

/** 定义一个对象组件。`create` 必须每次返回新实例，不能返回共享单例。 */
export function defineObject<T extends object>(name: string, create: () => T): ObjectComponentType<T> {
  const { id, existing } = claim('object', name);
  if (existing) return existing as ObjectComponentType<T>;
  const type: ObjectComponentType<T> = Object.freeze({ id, name, kind: 'object' as const, create });
  byName.set(name, type as AnyComponentType);
  byId[id] = type as AnyComponentType;
  return type;
}

/** 定义一个数值组件：每个字段一列 TypedArray，零对象分配。 */
export function defineNumeric<S extends NumSchema>(name: string, schema: S): NumericComponentType<S> {
  const { id, existing } = claim('numeric', name);
  if (existing) return existing as NumericComponentType<S>;
  const type: NumericComponentType<S> = Object.freeze({ id, name, kind: 'numeric' as const, schema });
  byName.set(name, type as AnyComponentType);
  byId[id] = type as AnyComponentType;
  return type;
}

/** 标签组件：只占签名位，不占存储。 */
export function defineTag(name: string): NumericComponentType<Record<string, never>> {
  return defineNumeric(name, {});
}

/** 按名字取回已定义组件（调试/工具用；正常代码直接持有类型常量）。 */
export function findComponent(name: string): AnyComponentType | undefined {
  return byName.get(name);
}

/** 按 id 取回组件类型（列分配、调试用）。 */
export function componentById(id: number): AnyComponentType | undefined {
  return byId[id];
}

/** 已定义组件数量（诊断用）。 */
export function componentCount(): number {
  return byId.length;
}

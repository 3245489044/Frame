/**
 * 持久化状态容器：一份 JSON 形态的存档，读写都走"克隆 → 变更 → 落盘 → 提交"。
 *
 * 为什么需要它：宿主侧常见写法是每个操作各写一遍
 * `structuredClone(state)` → 改 → `storage.setItem` → 失败再整块回滚。
 * 四处一分叉就会出现"某条路径忘了回滚""某条路径忘了补摘要（prepared 字段）"，
 * 界面上表现为"钱扣了但物品还在"这类幽灵状态。
 *
 * 口径：
 * - `parse` 是迁移与兜底的唯一入口：坏 JSON、旧版本、缺字段都在这里收敛成一份合法状态。
 * - `keys` 从主键到旧键，读取时逐个尝试（版本升级不需要在调用方写一串 ||）。
 * - 事务失败不改内存：draft 是副本，落盘才会替换当前状态。
 */

/** 只认这两个方法，localStorage / 内存 Map 适配器都能直接传。 */
export interface PersistedStorage {
  getItem(key: string): string | null;
  setItem(key: string, value: string): void;
}

export interface PersistedStoreOptions<T> {
  /** 主键在前、旧键在后；读取时按顺序尝试。 */
  readonly keys: readonly string[];
  readonly storage: PersistedStorage;
  /** 任意原始 JSON → 合法状态（版本迁移、字段收敛、坏数据兜底）。 */
  parse: (raw: unknown) => T;
  /** 落盘前补写派生字段（摘要等）；就地修改并返回同一对象即可。 */
  prepare?: (state: T) => T;
  /** 克隆函数；默认 `structuredClone`。旧运行环境可注入 JSON 往返。 */
  clone?: (state: T) => T;
}

export interface PersistedWrite {
  readonly ok: boolean;
  readonly error?: string;
}

export interface PersistedTransact<T> extends PersistedWrite {
  /** 成功时的新状态；失败时是原状态。 */
  readonly state: T;
}

export class PersistedStore<T> {
  private current: T;

  constructor(private readonly options: PersistedStoreOptions<T>) {
    this.current = options.parse(this.readRaw());
    this.current = this.prepare(this.current);
  }

  get state(): T {
    return this.current;
  }

  /** 重新从存储读取（外部改档、切换存档槽时用）。 */
  reload(): T {
    this.current = this.prepare(this.options.parse(this.readRaw()));
    return this.current;
  }

  /**
   * 事务：在副本上执行 `mutate`。
   * - 返回错误字符串：放弃，内存与存储都不动。
   * - 落盘抛错：放弃，内存不动，错误原样带回。
   * - 成功：替换内存状态并返回新状态。
   */
  transact<R>(mutate: (draft: T) => string | null, pick?: (draft: T) => R): PersistedTransact<T> & { value?: R } {
    const draft = this.clone(this.current);
    const failure = mutate(draft);
    if (failure !== null) return { ok: false, error: failure, state: this.current };
    // 派生字段必须在变更之后再补：先补会把旧摘要当成新摘要写盘。
    const prepared = this.prepare(draft);
    const error = this.write(prepared);
    if (error !== null) return { ok: false, error, state: this.current };
    const value = pick ? pick(prepared) : undefined;
    this.current = prepared;
    return { ok: true, state: prepared, value };
  }

  /** 直接落盘一份完整状态（不改内存）；返回错误字符串或 null。 */
  save(next: T): string | null {
    const prepared = this.prepare(this.clone(next));
    const error = this.write(prepared);
    if (error === null) this.current = prepared;
    return error;
  }

  private write(state: T): string | null {
    try {
      this.options.storage.setItem(this.options.keys[0]!, JSON.stringify(state));
      return null;
    } catch (error) {
      return error instanceof Error ? error.message : String(error);
    }
  }

  private readRaw(): unknown {
    for (const key of this.options.keys) {
      try {
        const text = this.options.storage.getItem(key);
        if (text) return JSON.parse(text) as unknown;
      } catch {
        // 单个键坏掉就试下一个；全部失败由 parse(null) 兜底成空档。
        continue;
      }
    }
    return null;
  }

  private prepare(state: T): T {
    return this.options.prepare ? this.options.prepare(state) : state;
  }

  private clone(state: T): T {
    if (this.options.clone) return this.options.clone(state);
    return structuredClone(state);
  }
}

export function createPersistedStore<T>(options: PersistedStoreOptions<T>): PersistedStore<T> {
  return new PersistedStore<T>(options);
}

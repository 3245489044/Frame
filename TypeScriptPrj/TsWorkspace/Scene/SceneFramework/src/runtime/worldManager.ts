/**
 * 世界生命周期管理：以 key 为缓存键，引用计数决定何时真正 dispose。
 *
 * - 同 key 并发 acquire 共享同一个工厂 Promise，工厂只会执行一次；
 * - 工厂失败不缓存 rejected Promise，下一次 acquire 会重新尝试；
 * - 每个 handle 的 release() 幂等，计数归零时 dispose 并从缓存移除。
 *
 * 可选常驻（residency）：
 * - keepAlive 默认 0，保持上面的即时释放行为；
 * - keepAlive > 0 时，计数归零的世界进入 idle 并留在缓存，超过上限按 LRU 淘汰；
 * - 命中 idle 世界视为复用（计入 reused），不会重新构建。
 *
 * 只要求世界具备 `dispose()`：世界内容（根节点、锚点、物理…）由调用方以泛型 W 带入，
 * 本文件不认识任何引擎类型。
 */

/** 可被管理器释放的世界：只需要一个幂等的 dispose。 */
export interface DisposableWorld {
  dispose(): void;
}

export interface WorldHandleOf<W extends DisposableWorld> {
  readonly key: string;
  readonly world: W;
  /** 幂等；计数归零时按常驻策略释放或转入 idle。 */
  release(): void;
}

export interface WorldManagerStats {
  readonly worlds: number;
  readonly built: number;
  readonly reused: number;
  readonly disposed: number;
}

export interface WorldManagerOf<W extends DisposableWorld> {
  acquire(key: string, factory: () => Promise<W>): Promise<WorldHandleOf<W>>;
  releaseAll(): void;
  stats(): WorldManagerStats;
}

export interface WorldManagerOptions {
  /** 计数归零后最多保留多少个空闲世界；默认 0 表示立即 dispose。 */
  keepAlive?: number;
  /** 仅供 LRU 时间戳使用；默认 Date.now，测试可注入。 */
  now?: () => number;
}

interface Entry<W extends DisposableWorld> {
  readonly key: string;
  world: W | null;
  pending: Promise<W> | null;
  refCount: number;
  /** releaseAll 或已卸载后为 true，避免迟到 resolve 泄漏世界。 */
  closed: boolean;
  /** 引用计数为 0 但被常驻策略保留。 */
  idle: boolean;
  /** LRU 主键：最后一次 acquire / 转入 idle 的时间戳。 */
  lastUsedAt: number;
  /** LRU 次键：同一时间戳下的稳定顺序（时间注入精度不足时仍可确定）。 */
  useSeq: number;
}

export class WorldManagerImpl<W extends DisposableWorld = DisposableWorld> implements WorldManagerOf<W> {
  private readonly entries = new Map<string, Entry<W>>();
  private readonly keepAlive: number;
  private readonly now: () => number;
  private builtCount = 0;
  private reusedCount = 0;
  private disposedCount = 0;
  private accessSeq = 0;

  constructor(options?: WorldManagerOptions) {
    const keepAlive = options?.keepAlive ?? 0;
    this.keepAlive = Number.isFinite(keepAlive) && keepAlive > 0 ? Math.floor(keepAlive) : 0;
    this.now = options?.now ?? Date.now;
  }

  async acquire(key: string, factory: () => Promise<W>): Promise<WorldHandleOf<W>> {
    const existing = this.entries.get(key);
    const entry: Entry<W> =
      existing ??
      {
        key,
        world: null,
        pending: null,
        refCount: 0,
        closed: false,
        idle: false,
        lastUsedAt: 0,
        useSeq: 0,
      };
    if (!existing) this.entries.set(key, entry);

    if (entry.world) {
      // 可能是 active，也可能是 idle 世界的复活；无论哪种都算复用。
      entry.idle = false;
      entry.lastUsedAt = this.now();
      entry.useSeq = ++this.accessSeq;
      entry.refCount++;
      this.reusedCount++;
      return this.makeHandle(entry, entry.world);
    }

    if (entry.pending) {
      this.reusedCount++;
      const pending = entry.pending;
      const world = await pending;
      entry.refCount++;
      return this.makeHandle(entry, world);
    }

    this.builtCount++;
    let pending: Promise<W>;
    try {
      pending = Promise.resolve(factory());
    } catch (error) {
      if (entry.refCount === 0 && !entry.world && this.entries.get(key) === entry) this.entries.delete(key);
      throw error;
    }

    entry.pending = pending.then(
      (world) => {
        entry.pending = null;
        if (entry.closed) {
          this.disposedCount++;
          world.dispose();
          // releaseAll 之后迟到的构建结果不能再交给调用方：交出去就是已释放的世界。
          throw new Error(`世界在构建完成前已被释放: ${entry.key}`);
        }
        entry.world = world;
        entry.lastUsedAt = this.now();
        entry.useSeq = ++this.accessSeq;
        return world;
      },
      (error: unknown) => {
        entry.pending = null;
        if (entry.refCount === 0 && !entry.world && this.entries.get(entry.key) === entry) {
          this.entries.delete(entry.key);
        }
        throw error;
      },
    );

    const world = await entry.pending;
    entry.refCount++;
    return this.makeHandle(entry, world);
  }

  releaseAll(): void {
    for (const entry of this.entries.values()) {
      entry.closed = true;
      entry.refCount = 0;
      entry.idle = false;
      const world = entry.world;
      entry.world = null;
      if (world) {
        this.disposedCount++;
        world.dispose();
      }
    }
    this.entries.clear();
  }

  /**
   * 立即释放全部 idle 世界并返回释放数量。
   * 实现层扩展，不加入 WorldManagerOf 契约；active 世界不受影响。
   */
  evictUnused(): number {
    const victims: Entry<W>[] = [];
    for (const entry of this.entries.values()) {
      if (entry.idle && entry.world) victims.push(entry);
    }
    for (const victim of victims) this.disposeEntry(victim);
    return victims.length;
  }

  stats(): WorldManagerStats {
    let worlds = 0;
    for (const entry of this.entries.values()) {
      if (entry.world) worlds++;
    }
    return { worlds, built: this.builtCount, reused: this.reusedCount, disposed: this.disposedCount };
  }

  private makeHandle(entry: Entry<W>, world: W): WorldHandleOf<W> {
    let released = false;
    return {
      key: entry.key,
      world,
      release: (): void => {
        if (released) return;
        released = true;

        if (entry.refCount > 0) entry.refCount--;
        if (entry.refCount > 0) return;

        const live = entry.world;
        if (!live) return;

        if (this.keepAlive > 0 && !entry.closed) {
          // 常驻：计数归零不 dispose，转入 idle 后按 LRU 控制在册空闲世界数。
          entry.idle = true;
          entry.lastUsedAt = this.now();
          entry.useSeq = ++this.accessSeq;
          this.evictIdleOverflow();
          return;
        }

        this.disposeEntry(entry);
      },
    };
  }

  /** 空闲世界数超过 keepAlive 时，淘汰最久未使用的一个（一次 release 最多超 1，循环兜底）。 */
  private evictIdleOverflow(): void {
    let idleCount = 0;
    for (const entry of this.entries.values()) {
      if (entry.idle && entry.world) idleCount++;
    }

    while (idleCount > this.keepAlive) {
      const victim = this.oldestIdle();
      if (!victim) return;
      this.disposeEntry(victim);
      idleCount--;
    }
  }

  private oldestIdle(): Entry<W> | null {
    let oldest: Entry<W> | null = null;
    for (const entry of this.entries.values()) {
      if (!entry.idle || !entry.world) continue;
      if (
        !oldest ||
        entry.lastUsedAt < oldest.lastUsedAt ||
        (entry.lastUsedAt === oldest.lastUsedAt && entry.useSeq < oldest.useSeq)
      ) {
        oldest = entry;
      }
    }
    return oldest;
  }

  private disposeEntry(entry: Entry<W>): void {
    const world = entry.world;
    entry.world = null;
    entry.idle = false;
    entry.closed = true;
    if (this.entries.get(entry.key) === entry) this.entries.delete(entry.key);
    if (world) {
      this.disposedCount++;
      world.dispose();
    }
  }
}
import {
  E_SHARED_OVER_RELEASE,
  E_SHARED_UNKNOWN,
  RenderPostError,
} from './errors.js';

/** 可释放资源的最小契约（THREE 的 Material / BufferGeometry / Texture 都满足）。 */
export interface DisposableResource {
  dispose(): void;
}

interface Entry {
  readonly resource: DisposableResource;
  refs: number;
}

/** 共享资源键：同键在同一注册表内只创建一次，最后一个使用者释放。 */
export const RENDER_POST_SHARED_KEYS = {
  /** 全屏三角形几何（-1..3 覆盖屏幕，所有 Pass 共用）。 */
  quadGeometry: 'renderPost/quadGeometry',
  /** 512×288 镜头脏污贴图（Grade 采样用）。 */
  lensDirt: 'renderPost/lensDirt',
} as const;

export type RenderPostSharedKey =
  (typeof RENDER_POST_SHARED_KEYS)[keyof typeof RENDER_POST_SHARED_KEYS];

/**
 * 共享资源引用计数表。
 *
 * 刻意做成**显式实例**而不是模块级单例：多管线共用一张表就传同一个实例，
 * 不共用就各自 new —— 模块顶层因此没有任何可变状态（03-C 的硬要求）。
 */
export class SharedResourceRegistry {
  private readonly entries = new Map<string, Entry>();

  /** 取用共享资源：首次用 `create` 建，之后同键返回同一实例并计数 +1。 */
  acquire<T extends DisposableResource>(key: string, create: () => T): T {
    const entry = this.entries.get(key);
    if (entry) {
      entry.refs++;
      return entry.resource as T;
    }
    const resource = create();
    this.entries.set(key, { resource, refs: 1 });
    return resource;
  }

  /**
   * 归还共享资源。`true` 表示这是最后一个使用者、资源已释放；`false` 表示只减了计数。
   * 未知键或计数已归零时抛稳定 code —— 说明 acquire/release 不配对，不静默略过。
   */
  release(key: string): boolean {
    const entry = this.entries.get(key);
    if (!entry) throw new RenderPostError(E_SHARED_UNKNOWN, key);
    if (entry.refs <= 0) throw new RenderPostError(E_SHARED_OVER_RELEASE, key);
    entry.refs--;
    if (entry.refs > 0) return false;
    this.entries.delete(key);
    entry.resource.dispose();
    return true;
  }

  refCount(key: string): number {
    return this.entries.get(key)?.refs ?? 0;
  }

  has(key: string): boolean {
    return this.entries.has(key);
  }

  /** 当前登记表快照（调试/断言用，按 acquire 顺序）。 */
  stats(): { key: string; refs: number }[] {
    return [...this.entries.entries()].map(([key, entry]) => ({ key, refs: entry.refs }));
  }

  /** 宿主退出兜底：无视计数强制释放全部并清表。 */
  disposeAll(): void {
    for (const entry of this.entries.values()) entry.resource.dispose();
    this.entries.clear();
  }
}

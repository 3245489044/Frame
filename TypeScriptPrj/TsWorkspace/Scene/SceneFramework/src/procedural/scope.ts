/**
 * 随机域（Scope）：一条随机流的身份。
 *
 * 一个 scope = 路径（哪一层、哪个实体）+ 派生口径 + 键格式版本。取流时只加"目的"这一小段：
 * `scope.stream('rooms')`；键长什么样由本文件统一拼，调用方不再手写复合键串。
 *
 * 两个版本格式：
 * - `v0`（旧键，逐字节一致）：路径取值与目的按 `:` 拼；目的位置可尾部追加或中置；
 * - `v1`（新层）：`v1|raid=…|site=…|@purpose`，带层名可读、可校验。
 *
 * 中性化边界：层级父子 / 目的声明 / 随机原语工厂均由适配层注入；本模块不持有层级词表，
 * 不调用任何随机原语实现。校验口径：父层挂错、取值非法一律抛错——编程错误，静默降级
 * 会让两条不同路径撞成同一个键。
 */

import { emitStream, streamListenerCount, type StreamEvent } from "./observe.js";

export type ScopeHash = 'fnv' | 'pair';
export type ScopeVersion = 'v0' | 'v1';

/** 旧键里"目的"的位置：末尾追加，或插入到第 n 段之前。 */
export type PurposePlacement = number | 'tail';

export interface ScopeSegment {
  readonly layer: string;
  readonly value: string;
}

/** 注册表适配：层级父子关系与目的声明由层级词表提供。 */
export interface ScopeRegistry {
  acceptsParent(layer: string, parent: string): boolean;
  parents(layer: string): readonly string[];
  isPurposeDeclared(layer: string, purpose: string): boolean;
  validatePath(segments: readonly ScopeSegment[]): string[];
}

/** 派生流工厂：把键 / 段值交给适配层的随机原语，返回类型由适配层决定。 */
export interface ScopeStreamFactories<TStream> {
  fnv(key: string): TStream;
  pair(a: string, b: string): TStream;
  salted(seed: string, salt: number): TStream;
}

export interface ScopeOptions<TStream> {
  readonly hash?: ScopeHash;
  readonly version?: ScopeVersion;
  readonly purposeAt?: PurposePlacement;
  readonly registry: ScopeRegistry;
  readonly factories: ScopeStreamFactories<TStream>;
  /** 派生流旁路观测回调；缺省走全局 observe 栈。 */
  readonly onStream?: (event: StreamEvent) => void;
}

/** 值合法性：非空、不含路径 / 键分隔符（`:` 与 `/`）。 */
export function isLegalSegmentValue(value: string): boolean {
  return value.length > 0 && !value.includes(':') && !value.includes('/');
}

export class RandomScope<TStream> {
  readonly segments: readonly ScopeSegment[];
  readonly hash: ScopeHash;
  readonly version: ScopeVersion;
  readonly purposeAt: PurposePlacement;
  private readonly registry: ScopeRegistry;
  private readonly factories: ScopeStreamFactories<TStream>;
  private readonly onStream: (event: StreamEvent) => void;

  constructor(segments: readonly ScopeSegment[], options: ScopeOptions<TStream>) {
    const pathIssues = options.registry.validatePath(segments);
    if (pathIssues.length > 0) {
      throw new Error(`[scope] 非法随机路径：${pathIssues.join('；')}`);
    }
    this.segments = segments;
    this.hash = options.hash ?? 'fnv';
    this.version = options.version ?? 'v0';
    this.purposeAt = options.purposeAt ?? 'tail';
    this.registry = options.registry;
    this.factories = options.factories;
    this.onStream = options.onStream ?? emitStream;
  }

  /** 当前 scope 的派生 profile 标识（写进旁路事件，供账本做 profile 门禁）。 */
  private profileId(): string {
    if (this.hash === 'pair') return 'pair-v0';
    return this.version === 'v1' ? 'layered-v1' : 'layered-v0';
  }

  /** 取根种子（`salted()` 用）；路径里必须有根层段。 */
  get raidSeed(): string {
    const root = this.segments[0];
    if (!root) throw new Error(`[scope] 空路径，无法取根种子：${this.describe()}`);
    return root.value;
  }

  /** 路径末段的层。 */
  get leafLayer(): string {
    const last = this.segments[this.segments.length - 1];
    if (!last) throw new Error('[scope] 空 scope 没有 leaf layer');
    return last.layer;
  }

  /** 开子流。父层关系不成立直接抛。 */
  child(layer: string, value: string): RandomScope<TStream> {
    if (!isLegalSegmentValue(value)) {
      throw new Error(
        `[scope] ${layer} 的取值非法：${JSON.stringify(value)}（不能为空或含 ":" / "/"）；路径 ${this.describe()}`,
      );
    }
    const parent = this.segments[this.segments.length - 1];
    if (!parent) {
      throw new Error(`[scope] 只能在根上开子层，收到 ${layer}`);
    }
    if (!this.registry.acceptsParent(layer, parent.layer)) {
      throw new Error(
        `[scope] ${layer} 不能挂在 ${parent.layer} 下（允许：${this.registry.parents(layer).join(' / ')}）；路径 ${this.describe()}`,
      );
    }
    return new RandomScope([...this.segments, { layer, value }], {
      hash: this.hash,
      version: this.version,
      purposeAt: this.purposeAt,
      registry: this.registry,
      factories: this.factories,
      onStream: this.onStream,
    });
  }

  withVersion(version: ScopeVersion): RandomScope<TStream> {
    return new RandomScope(this.segments, {
      hash: this.hash, version, purposeAt: this.purposeAt,
      registry: this.registry, factories: this.factories, onStream: this.onStream,
    });
  }

  withHash(hash: ScopeHash): RandomScope<TStream> {
    return new RandomScope(this.segments, {
      hash, version: this.version, purposeAt: this.purposeAt,
      registry: this.registry, factories: this.factories, onStream: this.onStream,
    });
  }

  /** 目的插入位置（旧键中置形态只在这里用一次）。 */
  withPurposeAt(purposeAt: PurposePlacement): RandomScope<TStream> {
    return new RandomScope(this.segments, {
      hash: this.hash, version: this.version, purposeAt,
      registry: this.registry, factories: this.factories, onStream: this.onStream,
    });
  }

  /** 可读路径：`root=opt-0/lot=lot@12,7`。 */
  describe(): string {
    return this.segments.map((segment) => `${segment.layer}=${segment.value}`).join('/');
  }

  /** 派生键。v0 与旧表达式逐字节一致；v1 带层名。 */
  key(purpose = ''): string {
    if (this.version === 'v1') {
      const parts = this.segments.map((segment) => `${segment.layer}=${segment.value}`);
      if (purpose.length > 0) parts.push(`@${purpose}`);
      return `v1|${parts.join('|')}`;
    }
    const tokens = this.segments.map((segment) => segment.value);
    if (purpose.length > 0) {
      const at =
        this.purposeAt === 'tail' ? tokens.length : Math.max(0, Math.min(this.purposeAt, tokens.length));
      tokens.splice(at, 0, purpose);
    }
    return tokens.join(':');
  }

  /** 目的实际属于哪一层：从最深的段往根找第一个声明过它的层，找不到退回末段。 */
  purposeLayer(purpose: string): string {
    if (purpose.length === 0) return this.leafLayer;
    for (let index = this.segments.length - 1; index >= 0; index--) {
      const layer = this.segments[index]!.layer;
      if (this.registry.isPurposeDeclared(layer, purpose)) return layer;
    }
    return this.leafLayer;
  }

  /** 是否需要派发事件：自定义回调总派发；默认全局口需有活跃监听（零分配短路）。 */
  private shouldEmit(): boolean {
    return this.onStream !== emitStream || streamListenerCount() > 0;
  }

  /** 取一条流。`pair` 口径只支持"两段、无目的"。 */
  stream(purpose = ''): TStream {
    const key = this.key(purpose);
    if (this.shouldEmit()) {
      this.onStream({
        key,
        path: this.describe(),
        segments: this.segments,
        layer: this.purposeLayer(purpose),
        purpose,
        hash: this.hash,
        profile: this.profileId(),
      });
    }
    if (this.hash === 'pair') {
      if (purpose.length > 0 || this.segments.length !== 2) {
        throw new Error(
          `[scope] pair 口径只支持两段路径且不带目的，收到 ${this.segments.length} 段 + "${purpose}"：${key}`,
        );
      }
      return this.factories.pair(this.segments[0]!.value, this.segments[1]!.value);
    }
    return this.factories.fnv(key);
  }

  /** 根种子加盐流。盐值变化不影响其他层。 */
  salted(salt: number): TStream {
    const seed = this.raidSeed;
    if (this.shouldEmit()) {
      this.onStream({
        key: `salted:${seed}:${salt}`,
        path: this.describe(),
        segments: this.segments,
        layer: this.segments[0]?.layer ?? '',
        purpose: `salted:${salt}`,
        hash: 'fnv',
        profile: this.profileId(),
      });
    }
    return this.factories.salted(seed, salt);
  }
}

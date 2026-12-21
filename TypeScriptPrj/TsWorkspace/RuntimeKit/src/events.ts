/**
 * 类型化事件总线：把散装回调收敛成可枚举、可退订的事件。
 *
 * 只做同步分发；订阅方自己决定何时消费。emit 期间订阅表变化不影响本轮分发
 * （先拷贝再遍历），避免"处理器里退订自己"导致漏发。
 *
 * 事件表由调用方以泛型给出（`EventBus<MyEventMap>`），本包不认识任何业务事件名。
 *
 * 引擎借鉴 03 §4 增量（Bevy EventReader/EventWriter 双缓冲）：
 * - `emit` 保持同步即时派发（等价 `emitNow`）；
 * - `defer(type, payload, phase)` 帧内入缓冲，`flush(phase)` 阶段末派发（默认 `frame-end`，另有 `physics-end`）；
 * - flush 先换缓冲再派发：派发期间新 `defer` 的事件进入下一轮缓冲，不打断当前遍历、不丢不乱序；
 * - `once` / `on(type, handler, { source })`：one-shot 连接与订阅来源追踪；
 * - `pending` / `pendingIn(phase)` / `stats()`：未消费计数与泄漏探针可查。
 */

/** 默认派发阶段：外层帧末。 */
export const EVENT_PHASE_FRAME_END = 'frame-end';
/** 固定步长模拟步末。 */
export const EVENT_PHASE_PHYSICS_END = 'physics-end';
/** 派发阶段：开放集合。 */
export type EventFlushPhase = typeof EVENT_PHASE_FRAME_END | typeof EVENT_PHASE_PHYSICS_END | (string & {});

export interface EventSubscriptionOptions {
  /** 订阅来源（系统 / 模块名），用于泄漏探针分组；缺省 `anonymous`。 */
  readonly source?: string;
}

export interface EventBusStats {
  /** 当前订阅者数量（所有事件类型合计）。 */
  readonly listeners: number;
  /** 尚未消费（未 flush）的缓冲事件总数。 */
  readonly pending: number;
  /** 各阶段未消费计数。 */
  readonly pendingByPhase: Readonly<Record<string, number>>;
  /** 经 `emit` 即时派发的事件次数。 */
  readonly delivered: number;
  /** 经 `defer` 入缓冲的事件累计次数。 */
  readonly deferredEnqueued: number;
  /** 经 `flush` 实际派发的事件累计次数。 */
  readonly deferredDelivered: number;
  /** 按订阅来源分组的订阅者数量。 */
  readonly sources: Readonly<Record<string, number>>;
}

type UnknownHandler = (payload: never) => void;

interface SubscriptionEntry {
  readonly handler: UnknownHandler;
  readonly once: boolean;
  readonly source: string;
}

interface DeferredItem {
  readonly type: PropertyKey;
  readonly payload: unknown;
}

export class EventBus<M> {
  private readonly handlers = new Map<keyof M, Map<UnknownHandler, SubscriptionEntry>>();
  private readonly buffers = new Map<string, DeferredItem[]>();
  private readonly flushing = new Set<string>();
  private delivered = 0;
  private deferredEnqueued = 0;
  private deferredDelivered = 0;

  emit<K extends keyof M>(type: K, payload: M[K]): void {
    this.delivered += 1;
    this.dispatch(type, payload);
  }

  /** 即时投递逃生口：与 `emit` 等价，语义上标明"不经过缓冲"。 */
  emitNow<K extends keyof M>(type: K, payload: M[K]): void {
    this.emit(type, payload);
  }

  /** 返回退订函数；同一个 handler 重复注册只生效一次。 */
  on<K extends keyof M>(type: K, handler: (payload: M[K]) => void, options: EventSubscriptionOptions = {}): () => void {
    let bucket = this.handlers.get(type);
    if (!bucket) {
      bucket = new Map<UnknownHandler, SubscriptionEntry>();
      this.handlers.set(type, bucket);
    }
    const key = handler as UnknownHandler;
    if (!bucket.has(key)) {
      bucket.set(key, { handler: key, once: false, source: options.source ?? 'anonymous' });
    }
    return () => this.off(type, handler);
  }

  /** 一次性订阅：首次投递后自动注销。 */
  once<K extends keyof M>(type: K, handler: (payload: M[K]) => void, options: EventSubscriptionOptions = {}): () => void {
    let bucket = this.handlers.get(type);
    if (!bucket) {
      bucket = new Map<UnknownHandler, SubscriptionEntry>();
      this.handlers.set(type, bucket);
    }
    const key = handler as UnknownHandler;
    bucket.set(key, { handler: key, once: true, source: options.source ?? 'anonymous' });
    return () => this.off(type, handler);
  }

  off<K extends keyof M>(type: K, handler: (payload: M[K]) => void): void {
    this.handlers.get(type)?.delete(handler as UnknownHandler);
  }

  /** 帧内入缓冲：到对应阶段 `flush` 才派发。phase 缺省 `frame-end`。 */
  defer<K extends keyof M>(type: K, payload: M[K], phase: EventFlushPhase = EVENT_PHASE_FRAME_END): void {
    let bucket = this.buffers.get(phase);
    if (!bucket) {
      bucket = [];
      this.buffers.set(phase, bucket);
    }
    bucket.push({ type, payload });
    this.deferredEnqueued += 1;
  }

  /**
   * 派发指定阶段缓冲中的事件：先换缓冲再遍历，返回本次派发的条数。
   * 派发期间 `defer` 的同阶段事件进入下一轮缓冲；同阶段重入 flush 返回 0。
   */
  flush(phase: EventFlushPhase = EVENT_PHASE_FRAME_END): number {
    if (this.flushing.has(phase)) return 0;
    const bucket = this.buffers.get(phase);
    if (!bucket || bucket.length === 0) return 0;
    this.buffers.set(phase, []);
    this.flushing.add(phase);
    let count = 0;
    try {
      for (const item of bucket) {
        this.deferredDelivered += 1;
        count += 1;
        this.dispatch(item.type as keyof M, item.payload as M[keyof M]);
      }
    } finally {
      this.flushing.delete(phase);
    }
    return count;
  }

  pendingIn(phase: EventFlushPhase = EVENT_PHASE_FRAME_END): number {
    return this.buffers.get(phase)?.length ?? 0;
  }

  get pending(): number {
    let total = 0;
    for (const bucket of this.buffers.values()) total += bucket.length;
    return total;
  }

  listenerCount(type: keyof M): number {
    return this.handlers.get(type)?.size ?? 0;
  }

  stats(): EventBusStats {
    let listeners = 0;
    const sources: Record<string, number> = {};
    for (const bucket of this.handlers.values()) {
      for (const entry of bucket.values()) {
        listeners += 1;
        sources[entry.source] = (sources[entry.source] ?? 0) + 1;
      }
    }
    const pendingByPhase: Record<string, number> = {};
    for (const [phase, bucket] of this.buffers) {
      if (bucket.length > 0) pendingByPhase[phase] = bucket.length;
    }
    return {
      listeners,
      pending: this.pending,
      pendingByPhase,
      delivered: this.delivered,
      deferredEnqueued: this.deferredEnqueued,
      deferredDelivered: this.deferredDelivered,
      sources,
    };
  }

  clear(): void {
    this.handlers.clear();
    this.buffers.clear();
  }

  private dispatch<K extends keyof M>(type: K, payload: M[K]): void {
    const bucket = this.handlers.get(type);
    if (!bucket) return;
    for (const entry of [...bucket.values()]) {
      // 一次性订阅在调用前移除：回调里再次 emit 不会重入第二次。
      if (entry.once) bucket.delete(entry.handler);
      (entry.handler as (value: M[K]) => void)(payload);
    }
  }
}
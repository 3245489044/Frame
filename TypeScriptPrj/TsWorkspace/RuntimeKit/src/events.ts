/**
 * 类型化事件总线：把散装回调收敛成可枚举、可退订的事件。
 *
 * 只做同步分发；订阅方自己决定何时消费。emit 期间订阅表变化不影响本轮分发
 * （先拷贝再遍历），避免"处理器里退订自己"导致漏发。
 *
 * 事件表由调用方以泛型给出（`EventBus<MyEventMap>`），本包不认识任何业务事件名。
 */

type UnknownHandler = (payload: never) => void;

export class EventBus<M> {
  private readonly handlers = new Map<keyof M, Set<UnknownHandler>>();

  emit<K extends keyof M>(type: K, payload: M[K]): void {
    const bucket = this.handlers.get(type);
    if (!bucket) return;
    for (const handler of [...bucket]) {
      (handler as (value: M[K]) => void)(payload);
    }
  }

  /** 返回退订函数；同一个 handler 重复注册只生效一次。 */
  on<K extends keyof M>(type: K, handler: (payload: M[K]) => void): () => void {
    let bucket = this.handlers.get(type);
    if (!bucket) {
      bucket = new Set<UnknownHandler>();
      this.handlers.set(type, bucket);
    }
    bucket.add(handler as UnknownHandler);
    return () => this.off(type, handler);
  }

  off<K extends keyof M>(type: K, handler: (payload: M[K]) => void): void {
    this.handlers.get(type)?.delete(handler as UnknownHandler);
  }

  clear(): void {
    this.handlers.clear();
  }

  listenerCount(type: keyof M): number {
    return this.handlers.get(type)?.size ?? 0;
  }
}
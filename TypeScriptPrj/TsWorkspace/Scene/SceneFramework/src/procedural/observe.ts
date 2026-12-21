/**
 * 随机流旁路观测栈：把"这次生成到底派生了哪些随机流"变成可读数据，给门禁与探针用。
 *
 * 纪律：
 * - 生成过程是纯函数链（同一 seed 同结果），观测口**不参与**派生决策，只旁听；
 * - 生命周期可嵌套（栈式 push/pop，返回 dispose）；未挂监听时 `emitStream` 只做一次长度判断，
 *   不产生对象；
 * - 层标识以字符串透传，具体层级词表由适配层约束。
 */

/** 派生流事件。 */
export interface StreamEvent {
  /** 派生出的旧键（v0）或命名键（v1），与随机流种子一一对应。 */
  readonly key: string;
  /** 路径的可读形态：`raid=opt-0/lot=lot@12,7`。 */
  readonly path: string;
  /** 结构化路径段（路径校验 / 注册表门禁用）。 */
  readonly segments?: readonly { readonly layer: string; readonly value: string }[];
  /** 目的所在层（取路径上"目的被打上的那一层"，常见是末段）。 */
  readonly layer: string;
  readonly purpose: string;
  /** 派生口径标识（如 `fnv` / `pair`）。 */
  readonly hash: string;
  /** 版本化派生 profile（如 `scene-v1` / `legacy-v0` / `layered-v0` / `pair-v0`）。 */
  readonly profile?: string;
}

type StreamSink = (event: StreamEvent) => void;

/** 全局监听：跨调用生命周期挂载（兼容旧 attach 用法）。 */
const sinks: StreamSink[] = [];
/** 显式作用域监听：`withObservedStreams` 期间优先于全局监听，避免并发/嵌套串账。 */
const scopedSinks: StreamSink[] = [];

/** 挂一个监听，返回摘除函数（重复调用安全）。 */
export function observeStreams(sink: StreamSink): () => void {
  sinks.push(sink);
  let disposed = false;
  return () => {
    if (disposed) return;
    disposed = true;
    const index = sinks.lastIndexOf(sink);
    if (index >= 0) sinks.splice(index, 1);
  };
}

/**
 * 显式观测作用域：仅在 `fn` 同步执行期间接收事件，结束自动摘除。
 * 作用域存在时优先派发给作用域监听，不向全局监听泄漏，避免并发生成串账。
 */
export function withObservedStreams<T>(sink: StreamSink, fn: () => T): T {
  scopedSinks.push(sink);
  try {
    return fn();
  } finally {
    const index = scopedSinks.lastIndexOf(sink);
    if (index >= 0) scopedSinks.splice(index, 1);
  }
}

/** 当前有效监听数（全局 + 作用域）；测试里用来断言"没有监听泄漏"。 */
export function streamListenerCount(): number {
  return sinks.length + scopedSinks.length;
}

/** 是否有任意活跃监听；供调用方在构造事件对象前做零分配短路。 */
export function hasStreamListeners(): boolean {
  return sinks.length > 0 || scopedSinks.length > 0;
}

function dispatch(targets: readonly StreamSink[], event: StreamEvent): void {
  for (let i = 0; i < targets.length; i += 1) {
    try {
      targets[i]!(event);
    } catch {
      // 观测是旁路：单个 sink 异常不能打断生成链路。
    }
  }
}

/** 广播一次派生。无监听时零分配；有作用域监听时优先派发给作用域。 */
export function emitStream(event: StreamEvent): void {
  if (scopedSinks.length > 0) {
    dispatch(scopedSinks, event);
    return;
  }
  if (sinks.length === 0) return;
  dispatch(sinks, event);
}

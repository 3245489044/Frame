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

const sinks: StreamSink[] = [];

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

/** 当前监听数；测试里用来断言"没有监听泄漏"。 */
export function streamListenerCount(): number {
  return sinks.length;
}

/** 广播一次派生。无监听时零分配。 */
export function emitStream(event: StreamEvent): void {
  if (sinks.length === 0) return;
  for (const sink of sinks) sink(event);
}

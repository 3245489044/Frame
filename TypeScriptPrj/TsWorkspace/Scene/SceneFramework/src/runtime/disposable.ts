/**
 * 资源释放协议。引擎无关；共享资源的引用计数由上层 Library 持有，
 * 实例只释放自有的几何/材质/贴图/事件订阅等。
 */
export interface Disposable {
  /** 释放所持资源；重复调用必须幂等。 */
  dispose(): void;
}

/** 判断对象是否实现 Disposable 协议（鸭子类型，避免依赖具体类）。 */
export function isDisposable(value: unknown): value is Disposable {
  return (
    typeof value === "object" &&
    value !== null &&
    typeof (value as Disposable).dispose === "function"
  );
}

/** 逐个释放；忽略 null/undefined，单项失败不阻断其余释放。 */
export function disposeAll(resources: Iterable<unknown>): void {
  for (const resource of resources) {
    if (!isDisposable(resource)) continue;
    try {
      resource.dispose();
    } catch {
      // 单项释放失败不阻断其余资源；共享资源由 Library 统一兜底回收。
    }
  }
}

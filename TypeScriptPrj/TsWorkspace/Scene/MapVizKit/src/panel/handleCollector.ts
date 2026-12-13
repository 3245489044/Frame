/**
 * 面板视图句柄收集器（MapVizKit，引擎无关）。
 *
 * 职责：归集一批已挂载视图的 `dispose()`，在切换条目 / 卸载面板时统一释放几何、材质、
 * 相机与帧资源。收集器本身不持生成请求状态、不调世界生成器、不构造 THREE / DOM；
 * 视图的挂载与输入仍由适配层完成，这里只收口生命周期。
 *
 * 纪律：
 * - 只收 `{ dispose(): void }` 形状的句柄；视图句柄由各视图组件返回；
 * - `clear()` 后句柄不可再用；重复挂载前先清空旧收集器，避免资源泄漏；
 * - 纯数据/纯函数层，零 THREE / 零 DOM / 零 fs。
 */

/** 可释放视图句柄的最小形状。 */
export interface ViewHandle {
  /** 释放本视图占用的几何 / 材质 / 控制器 / 帧循环资源。 */
  dispose(): void;
}

/**
 * 视图句柄收集器：按挂载顺序归集，统一释放。
 *
 * 泛型保留句柄自身类型，便于调用方在 `add()` 后继续访问视图句柄上的方法
 * （如三视口的 `refresh()`），同时把 dispose 纳管。
 */
export class ViewHandleCollector {
  private readonly handles: ViewHandle[] = [];

  /**
   * 登记一个视图句柄并原样返回，便于链式使用 / 继续调用视图方法。
   * @param handle 视图句柄（必须提供 `dispose()`）
   * @returns 传入的同一个句柄
   */
  add<T extends ViewHandle>(handle: T): T {
    this.handles.push(handle);
    return handle;
  }

  /** 依次释放已登记的全部视图句柄，并清空收集器。 */
  clear(): void {
    for (const handle of this.handles) {
      handle.dispose();
    }
    this.handles.length = 0;
  }

  /** 当前已登记未释放的视图句柄数量。 */
  get size(): number {
    return this.handles.length;
  }
}

/**
 * 绘制层：**把绘制帧落到某个表面上，只写变化的部分**。
 *
 * 表面是一个极小的接口（create/set/remove），所以：
 * - 浏览器里由 `dom.ts` 实现（真实 DOM）；
 * - 测试里用记录器实现，检查"第二次绘制零写入"这种差分性质；
 * - 未来要做 canvas 绘制，只需要再写一个表面实现，布局与门禁完全复用。
 *
 * 帧是树状（`frame.parent`），所以绘制顺序按**深度优先于 z**：父元素必须先于子元素创建。
 * 结构变更（创建/移除/换父）之后统一做一次 `ensureParent` 对账，避免"父帧重建、
 * 子帧签名未变被跳过"时留下挂在已脱离元素上的句柄。
 */

import type { UiFrame, UiPlan } from '../spec/types.js';

export interface UiHandle {
  /** 写入一帧；实现方负责逐属性比较，避免无意义的重排。 */
  set(frame: UiFrame, z: number): void;
  remove(): void;
  /** 结构对账：父键变了才真正搬动元素。 */
  ensureParent?(parent: string | null): void;
}

export interface UiSurface {
  create(frame: UiFrame): UiHandle;
  setActionHandler(handler: (action: string, value: string | number | undefined, event?: 'click' | 'dblclick' | 'input' | 'change') => void): void;
  setPointerHandler?(handler: (frame: UiFrame, phase: 'down' | 'move' | 'up' | 'cancel', pointer: PointerEvent) => void): void;
  /** 供产品做拖拽命中；不实现也不影响绘制。 */
  element?(key: string): unknown;
  dispose?(): void;
}

export interface PaintStats {
  readonly created: number;
  readonly updated: number;
  readonly removed: number;
  /** 与上次完全一致、被跳过的帧数。 */
  readonly skipped: number;
}

function signature(frame: UiFrame): string {
  return JSON.stringify([
    frame.tag,
    frame.parent,
    frame.rect,
    frame.style,
    frame.text ?? '',
    frame.attrs ?? {},
    frame.control ?? {},
    frame.interaction ?? {},
    frame.scroll ?? '',
    frame.gridPlace ?? null,
    frame.truncated ?? false,
  ]);
}

/** 深度优先于 z：父元素必须先于子元素创建；同层仍按 order 决定 z-index。 */
function paintOrder(frames: readonly UiFrame[]): UiFrame[] {
  const byKey = new Map(frames.map((frame) => [frame.key, frame]));
  const depths = new Map<string, number>();
  const depthOf = (key: string): number => {
    const hit = depths.get(key);
    if (hit !== undefined) return hit;
    const frame = byKey.get(key);
    let depth = 0;
    let cursor = frame?.parent ? byKey.get(frame.parent) : undefined;
    while (cursor) {
      depth++;
      cursor = cursor.parent ? byKey.get(cursor.parent) : undefined;
    }
    depths.set(key, depth);
    return depth;
  };
  return [...frames].sort((a, b) =>
    depthOf(a.key) - depthOf(b.key)
    || a.order - b.order
    || (a.key < b.key ? -1 : 1));
}

export class UiPainter {
  private readonly handles = new Map<string, { readonly handle: UiHandle; sig: string }>();
  private structureDirty = false;

  constructor(private readonly surface: UiSurface) {}

  paint(plan: UiPlan): PaintStats {
    let created = 0;
    let updated = 0;
    let skipped = 0;
    const alive = new Set<string>();
    const frames = paintOrder(plan.frames);

    frames.forEach((frame, index) => {
      alive.add(frame.key);
      const sig = signature(frame);
      const existing = this.handles.get(frame.key);
      if (!existing) {
        const handle = this.surface.create(frame);
        handle.set(frame, index);
        this.handles.set(frame.key, { handle, sig });
        created++;
        this.structureDirty = true;
        return;
      }
      if (existing.sig === sig) {
        skipped++;
        return;
      }
      existing.handle.set(frame, index);
      this.handles.set(frame.key, { handle: existing.handle, sig });
      updated++;
    });

    let removed = 0;
    for (const [key, entry] of this.handles) {
      if (alive.has(key)) continue;
      entry.handle.remove();
      this.handles.delete(key);
      removed++;
      this.structureDirty = true;
    }

    // 结构变更后统一对账：只搬真正挂错的元素，不重排整棵树（否则会重置滚动位置）。
    if (this.structureDirty) {
      for (const frame of frames) {
        this.handles.get(frame.key)?.handle.ensureParent?.(frame.parent);
      }
      this.structureDirty = false;
    }
    return { created, updated, removed, skipped };
  }

  element(key: string): unknown {
    return this.surface.element?.(key);
  }

  dispose(): void {
    for (const entry of this.handles.values()) entry.handle.remove();
    this.handles.clear();
  }
}

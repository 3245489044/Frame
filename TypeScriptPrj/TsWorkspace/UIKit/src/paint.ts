/**
 * 绘制层：**把绘制帧落到某个表面上，只写变化的部分**。
 *
 * 表面是一个极小的接口（create/set/remove），所以：
 * - 浏览器里由 `dom.ts` 实现（真实 DOM）；
 * - 测试里用记录器实现，检查"第二次绘制零写入"这种差分性质；
 * - 未来要做 canvas 绘制，只需要再写一个表面实现，布局与门禁完全复用。
 */

import type { UiFrame, UiPlan } from './types.js';

export interface UiHandle {
  /** 写入一帧；实现方负责逐属性比较，避免无意义的重排。 */
  set(frame: UiFrame, z: number): void;
  remove(): void;
}

export interface UiSurface {
  create(frame: UiFrame): UiHandle;
  setActionHandler(handler: (action: string, value: string | number | undefined) => void): void;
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
    frame.tag, frame.rect, frame.style, frame.text ?? '', frame.attrs ?? {}, frame.control ?? {},
  ]);
}

export class UiPainter {
  private readonly handles = new Map<string, { readonly handle: UiHandle; sig: string }>();

  constructor(private readonly surface: UiSurface) {}

  paint(plan: UiPlan): PaintStats {
    let created = 0;
    let updated = 0;
    let skipped = 0;
    const alive = new Set<string>();
    // order 决定绘制次序；z 只影响同层叠放，sort 后统一按最终次序写 z-index。
    const frames = [...plan.frames].sort((a, b) => a.order - b.order || (a.key < b.key ? -1 : 1));

    frames.forEach((frame, index) => {
      alive.add(frame.key);
      const sig = signature(frame);
      const existing = this.handles.get(frame.key);
      if (!existing) {
        const handle = this.surface.create(frame);
        handle.set(frame, index);
        this.handles.set(frame.key, { handle, sig });
        created++;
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
    }
    return { created, updated, removed, skipped };
  }

  dispose(): void {
    for (const entry of this.handles.values()) entry.handle.remove();
    this.handles.clear();
  }
}
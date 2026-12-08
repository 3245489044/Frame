/**
 * 搜索状态机：只负责"揭示了几件、搜完没有"，不碰 DOM 与世界坐标。
 *
 * 容器规格由调用方注入（`specOf`），框架不假设任何容器类别或时长。
 */

import type { ContainerSpec } from './items.js';

/** 最小容器视图；真实实现可带表现层字段，只要满足这个结构。 */
export interface SearchableContainer {
  readonly id: string;
  readonly kind: string;
  /** 只依赖格栅背包的件数，物品被取走后搜索总时长会跟着变短。 */
  readonly contents: { readonly count: number };
  searchElapsed: number;
  revealed: number;
  searchDone: boolean;
}

export interface SearchTick {
  /** 0..1 的搜索进度；已搜完固定为 1。 */
  readonly progress: number;
  /** 本帧新揭示的件数，用于界面增量刷新。 */
  readonly revealedCount: number;
  /** 本帧是否刚刚完成搜索（只会为 true 一次）。 */
  readonly justDone: boolean;
}

/** 容器规格查找函数：按 kind 返回规格。 */
export type ContainerSpecSource = (kind: string) => ContainerSpec;

export function searchDurationFor(spec: ContainerSpec, itemCount: number): number {
  return spec.baseSeconds + spec.perItemSeconds * Math.max(1, itemCount);
}

/** 第 i 件在 (i+1)/n 的总时长处揭示，保证"边搜边出"而不是最后一起亮。 */
export function revealedFor(itemCount: number, elapsed: number, duration: number): number {
  if (itemCount <= 0) return 0;
  if (duration <= 0) return itemCount;
  if (elapsed >= duration) return itemCount;
  return Math.min(itemCount, Math.floor((elapsed / duration) * itemCount + 1e-9));
}

export class SearchFlow {
  /** 当前绑定的容器 id；换目标不清空容器上已记录的揭示结果。 */
  targetId: string | null = null;

  constructor(private readonly specOf: ContainerSpecSource) {}

  focus(target: SearchableContainer | null): void {
    this.targetId = target?.id ?? null;
  }

  reset(): void {
    this.targetId = null;
  }

  duration(kind: string, itemCount: number): number {
    return searchDurationFor(this.specOf(kind), itemCount);
  }

  /**
   * 推进搜索。`onReveal` 是宿主接管可见性的钩子：按 uid 记录可见性的宿主（占位被拿走、
   * 放回物资会改变条目顺序）不能靠 `revealed` 这个数字推算前缀，应当在这里把
   * "应可见 N 件"翻译成自己的集合。不传则维持 `target.revealed` 计数语义。
   */
  tick(
    target: SearchableContainer | null,
    dt: number,
    holding: boolean,
    onReveal?: (revealed: number) => void,
  ): SearchTick {
    if (!target) return { progress: 0, revealedCount: 0, justDone: false };
    const itemCount = target.contents.count;
    const duration = this.duration(target.kind, itemCount);
    if (target.searchDone) return { progress: 1, revealedCount: 0, justDone: false };

    if (holding) {
      target.searchElapsed = Math.min(duration, target.searchElapsed + Math.max(0, dt));
    }
    const revealed = Math.min(itemCount, revealedFor(itemCount, target.searchElapsed, duration));
    const revealedCount = Math.max(0, revealed - target.revealed);
    target.revealed = revealed;
    const progress = duration <= 0 ? 1 : Math.min(1, target.searchElapsed / duration);

    if (target.searchElapsed + 1e-9 >= duration) {
      target.searchDone = true;
      onReveal?.(revealed);
      return { progress: 1, revealedCount, justDone: true };
    }
    onReveal?.(revealed);
    return { progress, revealedCount, justDone: false };
  }
}

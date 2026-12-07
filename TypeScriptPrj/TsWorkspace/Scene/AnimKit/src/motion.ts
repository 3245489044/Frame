/**
 * 动画基础数学：曲线表 + 弹簧内核的再导出。
 *
 * 数值原语（clamp / clampInt / lerp / damp / springStep）统一由 `scene-framework`
 * 的 math 层提供，本文件不再自带实现体，只保留曲线表与语义再导出。
 *
 * 弹簧只在 `channel` 的 spring 模式里用，因此这里不再提供 Spring 类：
 * 有状态的弹簧对象属于具体用法（rig 的步态、武器后坐），各自在自己的层里包。
 */

import { SPRING_MAX_STEP, clamp, smoothstep01, springStep, type SpringState } from "scene-framework";

export { SPRING_MAX_STEP, springStep };
export type { SpringState };

export type Curve = (t: number) => number;

export const curves: Record<'linear' | 'easeInOut' | 'easeInCubic' | 'easeOutCubic' | 'easeOutBack', Curve> = {
  linear: (t) => clamp(t, 0, 1),
  easeInOut: (t) => smoothstep01(t),
  easeInCubic: (t) => {
    const x = clamp(t, 0, 1);
    return x * x * x;
  },
  easeOutCubic: (t) => {
    const x = clamp(t, 0, 1);
    const inv = 1 - x;
    return 1 - inv * inv * inv;
  },
  /** 末段轻微过冲，用于切枪、抛壳一类"卡扣归位"。 */
  easeOutBack: (t) => {
    const x = clamp(t, 0, 1);
    const c = 1.70158;
    const inv = x - 1;
    return 1 + (c + 1) * inv * inv * inv + c * inv * inv;
  },
};

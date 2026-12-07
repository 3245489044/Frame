/**
 * 一维阻尼弹簧的数值积分：全 Frame 唯一一份实现。
 *
 * 显式欧拉弹簧在 30fps、大刚度下会过冲甚至发散，这里按 1/120 的固定子步积分，
 * 让 30fps 与 144fps 收敛到同一条轨迹（手感与帧率无关）。
 * 纯数值、零依赖。
 */

export interface SpringState {
  value: number;
  velocity: number;
}

/** 单步上限：dt 超过它就拆成多步。 */
export const SPRING_MAX_STEP = 1 / 120;

export function springStep(
  state: SpringState,
  target: number,
  stiffness: number,
  damping: number,
  dt: number,
  maxStep = SPRING_MAX_STEP,
): number {
  if (dt <= 0) return state.value;
  const steps = Math.max(1, Math.ceil(dt / maxStep));
  const h = dt / steps;
  for (let i = 0; i < steps; i++) {
    state.velocity += ((target - state.value) * stiffness - state.velocity * damping) * h;
    state.value += state.velocity * h;
  }
  return state.value;
}

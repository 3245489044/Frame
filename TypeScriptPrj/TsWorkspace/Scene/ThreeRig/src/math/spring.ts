export interface SpringState {
  x: number;
  v: number;
}

/** 一维弹簧阻尼：参考实现 ll() 的直接移植。 */
export function springStep(
  state: SpringState,
  target: number,
  stiffness: number,
  damping: number,
  dt: number,
): number {
  state.v += ((target - state.x) * stiffness - state.v * damping) * dt;
  state.x += state.v * dt;
  return state.x;
}

export class Spring {
  readonly state: SpringState = { x: 0, v: 0 };

  constructor(
    public stiffness: number,
    public damping: number,
  ) {}

  get value(): number {
    return this.state.x;
  }

  set(value: number): void {
    this.state.x = value;
    this.state.v = 0;
  }

  update(target: number, dt: number): number {
    return springStep(this.state, target, this.stiffness, this.damping, dt);
  }

  impulse(velocity: number): void {
    this.state.v += velocity;
  }
}

export const clamp = (value: number, min: number, max: number): number =>
  value < min ? min : value > max ? max : value;

export const lerp = (a: number, b: number, t: number): number => a + (b - a) * t;

export const smoothstep = (t: number): number => {
  const x = clamp(t, 0, 1);
  return x * x * (3 - 2 * x);
};

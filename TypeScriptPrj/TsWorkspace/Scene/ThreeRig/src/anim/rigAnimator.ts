import type * as THREE from 'three';

import type { QuadrupedEvent, QuadrupedInput } from './quadruped.js';

/**
 * 运动动画运行时的公共面：敌人只依赖这几个方法，
 * 四足 / 六足 / 八足可以互换，模型 builder 决定挂哪个。
 */
export interface RigAnimator {
  reset(position: THREE.Vector3, yaw: number): void;
  update(dt: number, time: number, input: QuadrupedInput): QuadrupedEvent[];
  kill(roll?: number, pitch?: number): void;
  damageImpulse(lateral: number, forward: number, damage: number): void;
  recoil(amount?: number): void;
}

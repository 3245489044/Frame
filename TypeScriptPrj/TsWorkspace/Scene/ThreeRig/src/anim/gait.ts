import * as THREE from 'three';

import { clamp, smoothstep } from '../math/spring.js';

export interface GaitLeg {
  name: string;
  /** +1 左侧，-1 右侧。 */
  side: number;
  /** 相对身体的静止前后偏移。 */
  footZ: number;
  /** +1 前腿，-1 后腿，用于髋关节前后偏移。 */
  fore: number;
}

export interface GaitConfig {
  legs: readonly GaitLeg[];
  /** 对角步态分组，例如 [[0, 3], [1, 2]]。 */
  pairs: readonly (readonly number[])[];
  /** 髋部到足端的横向距离。 */
  footLateral: number;
  swingBase: number;
  swingSpeedFactor: number;
  swingMin: number;
  swingMax: number;
  liftBase: number;
  liftSpeedFactor: number;
  liftMax: number;
  idleStepThreshold: number;
  moveStepThreshold: number;
  turnSpeedFactor: number;
  landingAdvance: number;
}

export interface Foot {
  position: THREE.Vector3;
  from: THREE.Vector3;
  to: THREE.Vector3;
}

export interface GaitInput {
  position: THREE.Vector3;
  yaw: number;
  speed: number;
  yawRate: number;
}

export interface FootstepEvent {
  type: 'footstep';
  pair: number;
  position: THREE.Vector3;
  speed: number;
}

export type GroundHeight = (x: number, z: number, fromY: number) => number;

/**
 * 通用四足步态规划器：参考实现 z(k) 的移植。
 * 只负责“脚该落在哪里”，不涉及骨骼与 IK。
 */
export class GaitPlanner {
  readonly feet: Foot[];
  private swingPair = -1;
  private swingTime = 0;
  private swingDuration = 0.2;
  private lift = 0.08;
  private lastPair = 1;
  private idleTime = 0;

  constructor(
    readonly config: GaitConfig,
    private readonly groundHeight: GroundHeight,
  ) {
    this.feet = config.legs.map(() => ({
      position: new THREE.Vector3(),
      from: new THREE.Vector3(),
      to: new THREE.Vector3(),
    }));
  }

  reset(position: THREE.Vector3, yaw: number): void {
    for (let i = 0; i < this.feet.length; i++) {
      const foot = this.feet[i];
      this.target(foot.position, i, position.x, position.z, yaw);
      foot.position.y = this.groundHeight(foot.position.x, foot.position.z, position.y + 0.6);
      foot.from.copy(foot.position);
      foot.to.copy(foot.position);
    }
    this.swingPair = -1;
    this.swingTime = 0;
    this.idleTime = 0;
    this.lastPair = 1;
  }

  update(dt: number, input: GaitInput): FootstepEvent | null {
    if (dt <= 0) return null;
    const config = this.config;
    const moving = input.speed > 0.15 || Math.abs(input.yawRate) > 0.25;
    const moveX = Math.sin(input.yaw) * input.speed;
    const moveZ = Math.cos(input.yaw) * input.speed;

    if (this.swingPair < 0) {
      this.idleTime = moving ? 0 : this.idleTime + dt;
      const effort = input.speed + Math.abs(input.yawRate) * config.turnSpeedFactor;
      const duration = clamp(
        config.swingBase - effort * config.swingSpeedFactor,
        config.swingMin,
        config.swingMax,
      );

      let chosen = -1;
      let best = 0;
      const probe = new THREE.Vector3();
      for (let pair = 0; pair < config.pairs.length; pair++) {
        let distance = 0;
        for (const leg of config.pairs[pair]) {
          this.target(
            probe,
            leg,
            input.position.x + moveX * duration,
            input.position.z + moveZ * duration,
            input.yaw + input.yawRate * duration,
          );
          const foot = this.feet[leg].position;
          distance = Math.max(distance, Math.hypot(probe.x - foot.x, probe.z - foot.z));
        }
        if (pair !== this.lastPair) distance *= 1.25;
        if (distance > best) {
          best = distance;
          chosen = pair;
        }
      }

      const threshold = moving
        ? config.moveStepThreshold
        : this.idleTime > 0.25
          ? config.idleStepThreshold
          : Number.POSITIVE_INFINITY;

      if (chosen >= 0 && best > threshold) {
        this.swingPair = chosen;
        this.swingTime = 0;
        this.swingDuration = duration;
        this.lift = config.liftBase + Math.min(config.liftMax, effort * config.liftSpeedFactor);
        for (const leg of config.pairs[chosen]) {
          const foot = this.feet[leg];
          foot.from.copy(foot.position);
          this.target(
            foot.to,
            leg,
            input.position.x + moveX * duration * config.landingAdvance,
            input.position.z + moveZ * duration * config.landingAdvance,
            input.yaw + input.yawRate * duration * config.landingAdvance,
          );
          foot.to.y = this.groundHeight(foot.to.x, foot.to.z, input.position.y + 0.6);
        }
      }
      return null;
    }

    this.swingTime += dt / this.swingDuration;
    const t = Math.min(1, this.swingTime);
    const eased = smoothstep(t);
    for (const leg of this.config.pairs[this.swingPair]) {
      const foot = this.feet[leg];
      foot.position.lerpVectors(foot.from, foot.to, eased);
      foot.position.y += Math.sin(Math.PI * t) * this.lift;
    }

    if (this.swingTime < 1) return null;
    const pair = this.swingPair;
    const landing = this.feet[this.config.pairs[pair][0]].position;
    const event: FootstepEvent = {
      type: 'footstep',
      pair,
      position: landing.clone(),
      speed: input.speed,
    };
    this.lastPair = pair;
    this.swingPair = -1;
    return event;
  }

  private target(
    out: THREE.Vector3,
    legIndex: number,
    bodyX: number,
    bodyZ: number,
    yaw: number,
  ): THREE.Vector3 {
    const leg = this.config.legs[legIndex];
    const cos = Math.cos(yaw);
    const sin = Math.sin(yaw);
    const lateral = leg.side * this.config.footLateral;
    out.x = bodyX + lateral * cos + leg.footZ * sin;
    out.z = bodyZ - lateral * sin + leg.footZ * cos;
    return out;
  }
}

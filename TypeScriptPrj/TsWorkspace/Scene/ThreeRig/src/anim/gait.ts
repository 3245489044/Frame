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
  /** 静止蠕移时容忍的落点偏差；超过就换脚。完全静止时偏差恒为 0，由下方时间参数接管。 */
  idleStepThreshold: number;
  moveStepThreshold: number;
  turnSpeedFactor: number;
  landingAdvance: number;
  /** 静止多久后开始原地重踏（秒），默认 0.25。 */
  idleStepWindow?: number;
  /** 原地重踏的间隔（秒），默认 0.9；对角交替，落点即当前静止位。 */
  idleStepInterval?: number;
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
  /** 原地重踏（脚未产生位移，只做抬起-落下）。消费方可据此跳过脚步音效。 */
  idle: boolean;
}

export type GroundHeight = (x: number, z: number, fromY: number) => number;

/**
 * 通用四足步态规划器：参考实现 z(k) 的移植。
 * 只负责“脚该落在哪里”，不涉及骨骼与 IK。
 *
 * 换脚有两条独立的判据：
 * 1) 位移判据——移动/蠕移时，比较“下一个落点”与当前脚位，超阈值就换（`moveStepThreshold` / `idleStepThreshold`）。
 * 2) 时间判据——完全静止时位移判据恒为 0、永远够不着阈值，所以由 `idleStepWindow` + `idleStepInterval` 驱动原地重踏。
 *    旧的单一位移判据在这里是死分支：脚已经在静止位上，最多只能测到浮点误差。
 */
export class GaitPlanner {
  readonly feet: Foot[];
  private swingPair = -1;
  private swingTime = 0;
  private swingDuration = 0.2;
  private lift = 0.08;
  private swingIdle = false;
  private lastPair = 1;
  private idleTime = 0;
  private idleTimer = 0;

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
    this.swingIdle = false;
    this.idleTime = 0;
    this.idleTimer = 0;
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
      this.idleTimer = moving ? 0 : this.idleTimer + dt;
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
        : this.idleTime > (config.idleStepWindow ?? 0.25)
          ? config.idleStepThreshold
          : Number.POSITIVE_INFINITY;

      if (chosen >= 0 && best > threshold) {
        this.beginSwing(chosen, duration, effort, input, config.landingAdvance, false);
        return null;
      }

      // 完全静止：位移判据恒为 0，改由时间驱动原地重踏，对角交替。
      if (
        !moving &&
        this.idleTime > (config.idleStepWindow ?? 0.25) &&
        this.idleTimer >= (config.idleStepInterval ?? 0.9)
      ) {
        this.beginSwing((this.lastPair + 1) % config.pairs.length, duration, effort, input, 0, true);
        this.idleTimer = 0;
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
      idle: this.swingIdle,
    };
    this.lastPair = pair;
    this.swingPair = -1;
    return event;
  }

  /** 起摆：定住抬脚高度，算出落点（`advance` 为 0 时即原地重踏）。 */
  private beginSwing(
    pair: number,
    duration: number,
    effort: number,
    input: GaitInput,
    advance: number,
    idle: boolean,
  ): void {
    const config = this.config;
    this.swingPair = pair;
    this.swingTime = 0;
    this.swingDuration = duration;
    this.lift = config.liftBase + Math.min(config.liftMax, effort * config.liftSpeedFactor);
    this.swingIdle = idle;
    for (const leg of config.pairs[pair]) {
      const foot = this.feet[leg];
      foot.from.copy(foot.position);
      this.target(
        foot.to,
        leg,
        input.position.x + Math.sin(input.yaw) * input.speed * duration * advance,
        input.position.z + Math.cos(input.yaw) * input.speed * duration * advance,
        input.yaw + input.yawRate * duration * advance,
      );
      foot.to.y = this.groundHeight(foot.to.x, foot.to.z, input.position.y + 0.6);
    }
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

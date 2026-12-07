import * as THREE from 'three';

import type { SkinnedModel } from '../rig/skinned.js';
import { GaitPlanner, type Foot, type FootstepEvent, type GroundHeight, type GaitConfig } from './gait.js';
import { solveLegIK, type LegSolution } from '../math/ik.js';
import { Spring, clamp } from '../math/spring.js';

export interface QuadrupedBoneNames {
  body: string;
  head: string;
  turret: string;
  gun: string;
  antenna: string;
  abdomenPrefix: string;
  thighPrefix: string;
  shinPrefix: string;
}

export interface QuadrupedSprings {
  lateral: [number, number];
  pitch: [number, number];
  roll: [number, number];
  vertical: [number, number];
  antenna: [number, number];
  antennaTwist: [number, number];
}

export interface QuadrupedConfig {
  stand: number;
  L1: number;
  L2: number;
  l0: number;
  hipX: number;
  hipY: number;
  hipZ: number;
  footR: number;
  gait: GaitConfig;
  bones?: Partial<QuadrupedBoneNames>;
  springs?: Partial<QuadrupedSprings>;
}

export interface QuadrupedInput {
  position: THREE.Vector3;
  yaw: number;
  speed: number;
  yawRate: number;
  crouch?: number;
  aimYaw?: number;
  aimPitch?: number;
  headYaw?: number;
  headPitch?: number;
  alive?: boolean;
}

export type QuadrupedEvent = FootstepEvent | { type: 'died' };

const DEFAULT_BONES: QuadrupedBoneNames = {
  body: 'body',
  head: 'head',
  turret: 'turret',
  gun: 'gun',
  antenna: 'antenna',
  abdomenPrefix: 'abd',
  thighPrefix: 'thigh',
  shinPrefix: 'shin',
};

const DEFAULT_SPRINGS: QuadrupedSprings = {
  lateral: [110, 13],
  pitch: [130, 15],
  roll: [130, 15],
  vertical: [160, 17],
  antenna: [60, 5],
  antennaTwist: [60, 5],
};

/**
 * 通用四足动画运行时：参考实现 jS / z / I 的移植。
 *
 * 输入只有位置、速度、朝向变化和地形高度，输出骨骼姿态与脚步事件。
 * 换一种四足不必改运行时，只需换模型、骨骼命名与 GaitConfig。
 */
export class QuadrupedAnimator {
  readonly feet: readonly Foot[];
  private readonly gait: GaitPlanner;
  private readonly bones: QuadrupedBoneNames;
  private readonly springs: Record<keyof QuadrupedSprings, Spring>;
  private readonly solution: LegSolution = { abd: 0, hip: 0, knee: 0, reach: 0 };
  private prevSpeed = 0;
  private phase = 0;
  private dieRoll = 0;
  private diePitch = 0;
  private dead = false;
  private pendingDeath = false;

  constructor(
    readonly model: SkinnedModel,
    readonly config: QuadrupedConfig,
    groundHeight: GroundHeight,
  ) {
    this.gait = new GaitPlanner(config.gait, groundHeight);
    this.feet = this.gait.feet;
    this.bones = { ...DEFAULT_BONES, ...config.bones };
    const springs = { ...DEFAULT_SPRINGS, ...config.springs };
    this.springs = {
      lateral: new Spring(springs.lateral[0], springs.lateral[1]),
      pitch: new Spring(springs.pitch[0], springs.pitch[1]),
      roll: new Spring(springs.roll[0], springs.roll[1]),
      vertical: new Spring(springs.vertical[0], springs.vertical[1]),
      antenna: new Spring(springs.antenna[0], springs.antenna[1]),
      antennaTwist: new Spring(springs.antennaTwist[0], springs.antennaTwist[1]),
    };
  }

  reset(position: THREE.Vector3, yaw: number): void {
    this.model.group.position.copy(position);
    this.model.group.rotation.y = yaw;
    this.gait.reset(position, yaw);
    for (const spring of Object.values(this.springs)) spring.set(0);
    this.prevSpeed = 0;
    this.dead = false;
    this.dieRoll = 0;
    this.diePitch = 0;
    this.pendingDeath = false;
  }

  update(dt: number, time: number, input: QuadrupedInput): QuadrupedEvent[] {
    const events: QuadrupedEvent[] = [];
    const step = this.gait.update(dt, input);
    if (step) events.push(step);
    if (this.pendingDeath) {
      events.push({ type: 'died' });
      this.pendingDeath = false;
    }

    const alive = input.alive ?? !this.dead;
    const feet = this.feet;
    const front = (feet[0].position.y + feet[1].position.y) * 0.5;
    const rear = (feet[2].position.y + feet[3].position.y) * 0.5;
    const left = (feet[0].position.y + feet[2].position.y) * 0.5;
    const right = (feet[1].position.y + feet[3].position.y) * 0.5;
    const groundDelta = (front + rear) * 0.5 - input.position.y;
    const accel = dt > 0 ? (input.speed - this.prevSpeed) / dt : 0;

    let pitchTarget = Math.atan2(rear - front, 0.8) * 0.6 + clamp(accel * 0.006, -0.07, 0.07);
    let rollTarget =
      Math.atan2(left - right, 0.55) * 0.6 + clamp(input.yawRate * input.speed * 0.02, -0.12, 0.12);
    let liftTarget = groundDelta * 0.45 - Math.min(0.05, input.speed * 0.011);

    if (!alive) {
      pitchTarget = this.diePitch;
      rollTarget = this.dieRoll;
      liftTarget = 0;
    }

    const pitch = this.springs.pitch.update(pitchTarget, dt);
    const roll = this.springs.roll.update(rollTarget, dt);
    const lateral = this.springs.lateral.update(0, dt);
    const vertical = this.springs.vertical.update(liftTarget, dt);
    const bob = alive ? Math.sin(time * 1.7 + this.phase) * 0.004 : 0;
    const bodyY = this.config.stand + vertical - (input.crouch ?? 0) + bob;

    this.model.group.position.copy(input.position);
    this.model.group.rotation.y = input.yaw;

    const body = this.model.bones[this.bones.body];
    if (body) {
      body.position.set(lateral, bodyY, 0);
      body.rotation.set(pitch, 0, roll);
    }

    const turret = this.model.bones[this.bones.turret];
    if (turret) turret.rotation.y = input.aimYaw ?? 0;
    const gun = this.model.bones[this.bones.gun];
    if (gun) gun.rotation.x = (input.aimPitch ?? 0) - pitch * 0.5;
    const head = this.model.bones[this.bones.head];
    if (head) head.rotation.set(input.headPitch ?? 0, input.headYaw ?? 0, 0);

    const antenna = this.model.bones[this.bones.antenna];
    if (antenna) {
      const swing = this.springs.antenna.update(clamp(-accel * 0.03 - pitch, -0.6, 0.6), dt);
      const twist = this.springs.antennaTwist.update(
        clamp(input.yawRate * 0.12 - roll, -0.6, 0.6),
        dt,
      );
      antenna.rotation.set(swing, 0, twist);
    }

    this.applyLegs(input, bodyY, lateral, pitch, roll);
    this.prevSpeed = input.speed;
    return events;
  }

  /** 受击冲量：lateral 为侧向分量，forward 为前后分量，damage 用于缩放。 */
  damageImpulse(lateral: number, forward: number, damage: number): void {
    const strength = Math.min(1.6, damage / 28);
    this.springs.lateral.impulse(lateral * 1.4 * strength);
    this.springs.roll.impulse(-lateral * 3.2 * strength);
    this.springs.pitch.impulse(forward * 2.4 * strength);
    this.springs.vertical.impulse(-0.5 * strength);
  }

  recoil(amount = 1): void {
    this.springs.pitch.impulse(amount);
    this.springs.vertical.impulse(-amount * 0.25);
  }

  kill(roll = 0.4, pitch = 0): void {
    this.dead = true;
    this.dieRoll = roll;
    this.diePitch = pitch;
    this.pendingDeath = true;
    this.springs.roll.impulse(roll * 3);
    this.springs.pitch.impulse(pitch * 2);
  }

  private applyLegs(
    input: QuadrupedInput,
    bodyY: number,
    bodyLateral: number,
    pitch: number,
    roll: number,
  ): void {
    const config = this.config;
    const cosYaw = Math.cos(input.yaw);
    const sinYaw = Math.sin(input.yaw);
    const cosPitch = Math.cos(pitch);
    const sinPitch = Math.sin(pitch);
    const cosRoll = Math.cos(roll);
    const sinRoll = Math.sin(roll);
    const legs = config.gait.legs;

    for (let i = 0; i < legs.length; i++) {
      const foot = this.feet[i].position;
      const fx = foot.x - input.position.x;
      const fy = foot.y + config.footR * 0.6 - input.position.y;
      const fz = foot.z - input.position.z;

      const lateral = fx * cosYaw - fz * sinYaw - bodyLateral;
      const height = fy - bodyY;
      const forward = fx * sinYaw + fz * cosYaw;

      const pitchedY = height * cosPitch + forward * sinPitch;
      const pitchedZ = -height * sinPitch + forward * cosPitch;
      const rolledX = lateral * cosRoll + pitchedY * sinRoll;
      const rolledY = -lateral * sinRoll + pitchedY * cosRoll;

      const leg = legs[i];
      solveLegIK(
        this.solution,
        rolledX - leg.side * config.hipX,
        rolledY - config.hipY,
        pitchedZ - leg.fore * config.hipZ,
        leg.side,
        config.l0,
        config.L1,
        config.L2 - config.footR * 0.6,
      );

      const abdomen = this.model.bones[this.bones.abdomenPrefix + leg.name];
      const thigh = this.model.bones[this.bones.thighPrefix + leg.name];
      const shin = this.model.bones[this.bones.shinPrefix + leg.name];
      if (abdomen) abdomen.rotation.z = this.solution.abd;
      if (thigh) thigh.rotation.x = this.solution.hip;
      if (shin) shin.rotation.x = this.solution.knee;
    }
  }
}

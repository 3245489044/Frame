import * as THREE from 'three';

import type { SkinnedModel } from '../rig/skinned.js';
import { GaitPlanner, type Foot, type GroundHeight, type GaitConfig } from './gait.js';
import { solveLegIK, type LegSolution } from '../math/ik.js';
import { Spring, clamp } from '../math/spring.js';
import type { QuadrupedEvent, QuadrupedInput } from './quadruped.js';

export interface PolypedBoneNames {
  body: string;
  head: string;
  jaw: string;
  abdomenPrefix: string;
  thighPrefix: string;
  shinPrefix: string;
}

export interface PolypedSprings {
  lateral: [number, number];
  pitch: [number, number];
  roll: [number, number];
  vertical: [number, number];
  head: [number, number];
}

export interface PolypedConfig {
  stand: number;
  L1: number;
  L2: number;
  l0: number;
  hipX: number;
  hipY: number;
  hipZ: number;
  footR: number;
  /** 前后足组支撑面跨度，用于俯仰；中间足不参与。 */
  bodySpan: number;
  /** 左右足组支撑面宽度，用于横滚。 */
  bodyWidth: number;
  gait: GaitConfig;
  bones?: Partial<PolypedBoneNames>;
  springs?: Partial<PolypedSprings>;
}

const DEFAULT_BONES: PolypedBoneNames = {
  body: 'body',
  head: 'head',
  jaw: 'jaw',
  abdomenPrefix: 'abd',
  thighPrefix: 'thigh',
  shinPrefix: 'shin',
};

const DEFAULT_SPRINGS: PolypedSprings = {
  lateral: [100, 12],
  pitch: [120, 14],
  roll: [120, 14],
  vertical: [150, 16],
  head: [70, 8],
};

/**
 * 通用 N 足（六足/八足）动画运行时：复用四足的步态规划与 IK，
 * 只把“身体支撑面”从前后两对推广成前/中/后三组与左右两组。
 *
 * 输入只有位置、速度、朝向变化和地形高度，输出骨骼姿态与脚步事件；
 * 换一种多足不必改运行时，只需换模型、骨骼命名与 GaitConfig。
 */
export class PolypedAnimator {
  readonly feet: readonly Foot[];
  private readonly gait: GaitPlanner;
  private readonly bones: PolypedBoneNames;
  private readonly springs: Record<keyof PolypedSprings, Spring>;
  private readonly solution: LegSolution = { abd: 0, hip: 0, knee: 0, reach: 0 };
  private readonly front: number[] = [];
  private readonly rear: number[] = [];
  private readonly left: number[] = [];
  private readonly right: number[] = [];
  private prevSpeed = 0;
  private phase = 0;
  private dieRoll = 0;
  private diePitch = 0;
  private dead = false;
  private pendingDeath = false;

  constructor(
    readonly model: SkinnedModel,
    readonly config: PolypedConfig,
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
      head: new Spring(springs.head[0], springs.head[1]),
    };
    for (let i = 0; i < config.gait.legs.length; i++) {
      const leg = config.gait.legs[i];
      if (leg.fore > 0) this.front.push(i);
      else if (leg.fore < 0) this.rear.push(i);
      if (leg.side > 0) this.left.push(i);
      else this.right.push(i);
    }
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
    const front = this.average(feet, this.front);
    const rear = this.average(feet, this.rear);
    const left = this.average(feet, this.left);
    const right = this.average(feet, this.right);
    const ground = this.average(feet, null);
    const groundDelta = ground - input.position.y;
    const accel = dt > 0 ? (input.speed - this.prevSpeed) / dt : 0;

    let pitchTarget = Math.atan2(rear - front, this.config.bodySpan) * 0.6 + clamp(accel * 0.006, -0.07, 0.07);
    let rollTarget =
      Math.atan2(left - right, this.config.bodyWidth) * 0.6 + clamp(input.yawRate * input.speed * 0.02, -0.12, 0.12);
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

    const head = this.model.bones[this.bones.head];
    if (head) {
      const swing = this.springs.head.update(clamp((input.headPitch ?? 0) - pitch * 0.4, -0.4, 0.4), dt);
      head.rotation.set(swing, input.headYaw ?? 0, 0);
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

  kill(roll = 0.45, pitch = 0.05): void {
    this.dead = true;
    this.dieRoll = roll;
    this.diePitch = pitch;
    this.pendingDeath = true;
    this.springs.roll.impulse(roll * 3);
    this.springs.pitch.impulse(pitch * 2);
  }

  /** 后坐力：多足没有持枪姿态，只把身体向后压一下。 */
  recoil(amount = 1): void {
    this.springs.lateral.impulse(-amount * 0.06);
    this.springs.vertical.impulse(-amount * 0.04);
  }

  private average(feet: readonly Foot[], indices: readonly number[] | null): number {
    const list = indices ?? this.feet.map((_, index) => index);
    if (list.length === 0) return 0;
    let sum = 0;
    for (const index of list) sum += feet[index].position.y;
    return sum / list.length;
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

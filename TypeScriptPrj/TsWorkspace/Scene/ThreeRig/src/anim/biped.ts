import * as THREE from 'three';

import type { SkinnedModel } from '../rig/skinned.js';
import { GaitPlanner, type Foot, type FootstepEvent, type GroundHeight, type GaitConfig } from './gait.js';
import { solveLegIK, type LegSolution } from '../math/ik.js';
import { Spring, clamp } from '../math/spring.js';
import type { QuadrupedInput } from './quadruped.js';

/**
 * 双足运动内核：两条腿的步态 + 骨盆平衡 + 摆臂。
 *
 * 与四足的关系是"同一套零件的少腿版本"，不是另写一套：
 * - 落点仍由 `GaitPlanner` 算（把 `pairs` 拆成 `[[0], [1]]` 就是左右交替支撑），
 *   所以"何时换脚、抬多高、落点提前多少"这些参数与四足共用一份语义；
 * - 关节仍由 `solveLegIK` 解两骨，只是髋不再有独立的 abd 骨，`abd` 直接落到大腿的 z；
 * - 新增的只有三件人形必需、四足不需要的东西：
 *   1. 骨盆的左右摆与上下起伏（俗称"重心的图 8 字"），腿越长越明显；
 *   2. 脚掌摆平（`-(hip + knee)`），否则刚性蒙皮的脚板会像划桨一样斜插进地面；
 *   3. 摆臂与上身反扭——手臂与同侧腿反相，是"像人走路"最廉价也最有效的一条。
 *
 * 死亡沿用四足的弹簧侧翻：`kill()` 之后腿不再解 IK，改由骨盆弹簧带倒。
 */
export interface BipedBoneNames {
  /** 骨盆：IK 的基准骨，也是走路起伏的载体。 */
  readonly hips: string;
  readonly spine: string;
  readonly chest: string;
  readonly neck?: string;
  readonly head: string;
  /** 左右腿的实例后缀（与骨架里的 `thigh{id}` 对应）。 */
  readonly legIds: readonly [string, string];
  readonly thighPrefix?: string;
  readonly shinPrefix?: string;
  readonly footPrefix?: string;
  readonly toePrefix?: string;
  /** 手臂根骨前缀（`upperarm{id}`），没有手臂就不摆。 */
  readonly armPrefix?: string;
  readonly forearmPrefix?: string;
}

export interface BipedSprings {
  readonly pitch: [number, number];
  readonly roll: [number, number];
  readonly vertical: [number, number];
  readonly sway: [number, number];
}

export interface BipedConfig {
  /** 站立时骨盆离地高度。 */
  readonly stand: number;
  /** 髋到身体中线的横向距离。 */
  readonly hipX: number;
  /** 大腿长度。 */
  readonly L1: number;
  /** 小腿长度。 */
  readonly L2: number;
  /** 踝到脚底的高度，决定脚掌贴地时的补偿量。 */
  readonly footHeight: number;
  /** 髋关节的横向偏移量（IK 的 l0）。 */
  readonly hipOffset?: number;
  readonly gait: GaitConfig;
  readonly bones?: Partial<BipedBoneNames>;
  readonly springs?: Partial<BipedSprings>;
  /** 摆臂幅度（弧度），0 表示不摆。 */
  readonly armSwing?: number;
}

export type BipedEvent = FootstepEvent | { type: 'died' };

interface LegBones {
  readonly thigh?: THREE.Object3D;
  readonly shin?: THREE.Object3D;
  readonly foot?: THREE.Object3D;
  readonly toe?: THREE.Object3D;
}

const DEFAULT_BONES: BipedBoneNames = {
  hips: 'hips',
  spine: 'spine01',
  chest: 'chest',
  head: 'head',
  legIds: ['L', 'R'],
  thighPrefix: 'thigh',
  shinPrefix: 'shin',
  footPrefix: 'foot',
  toePrefix: 'toe',
};

const DEFAULT_SPRINGS: BipedSprings = {
  // 比四足软：人的骨盆摆动是"跟着走"的低频运动，不是被地面弹起来的抖动。
  pitch: [70, 11],
  roll: [85, 12],
  vertical: [95, 13],
  sway: [60, 10],
};

export class BipedAnimator {
  readonly feet: readonly Foot[];
  private readonly gait: GaitPlanner;
  private readonly bones: BipedBoneNames;
  private readonly springs: Record<keyof BipedSprings, Spring>;
  private readonly solution: LegSolution = { abd: 0, hip: 0, knee: 0, reach: 0 };
  private readonly legs: LegBones[];
  private readonly arms: { upperarm?: THREE.Object3D; forearm?: THREE.Object3D }[];
  private readonly torso: { hips?: THREE.Object3D; spine?: THREE.Object3D; chest?: THREE.Object3D; head?: THREE.Object3D };
  private prevSpeed = 0;
  private stride = 0;
  private dieRoll = 0;
  private diePitch = 0;
  private dead = false;
  private pendingDeath = false;

  constructor(
    readonly model: SkinnedModel,
    readonly config: BipedConfig,
    groundHeight: GroundHeight,
  ) {
    this.gait = new GaitPlanner(config.gait, groundHeight);
    this.feet = this.gait.feet;
    this.bones = { ...DEFAULT_BONES, ...config.bones };
    const springs = { ...DEFAULT_SPRINGS, ...config.springs };
    this.springs = {
      pitch: new Spring(springs.pitch[0], springs.pitch[1]),
      roll: new Spring(springs.roll[0], springs.roll[1]),
      vertical: new Spring(springs.vertical[0], springs.vertical[1]),
      sway: new Spring(springs.sway[0], springs.sway[1]),
    };

    const bones = this.model.bones;
    const legIds = this.bones.legIds;
    this.legs = legIds.map((id) => ({
      thigh: bones[(this.bones.thighPrefix ?? 'thigh') + id],
      shin: bones[(this.bones.shinPrefix ?? 'shin') + id],
      foot: bones[(this.bones.footPrefix ?? 'foot') + id],
      toe: bones[(this.bones.toePrefix ?? 'toe') + id],
    }));
    const armPrefix = this.bones.armPrefix;
    this.arms = armPrefix
      ? legIds.map((id) => ({
          upperarm: bones[armPrefix + id],
          forearm: bones[(this.bones.forearmPrefix ?? 'forearm') + id],
        }))
      : [];
    this.torso = {
      hips: bones[this.bones.hips],
      spine: bones[this.bones.spine],
      chest: bones[this.bones.chest],
      head: bones[this.bones.head],
    };
  }

  reset(position: THREE.Vector3, yaw: number): void {
    this.model.group.position.copy(position);
    this.model.group.rotation.y = yaw;
    this.gait.reset(position, yaw);
    for (const spring of Object.values(this.springs)) spring.set(0);
    this.prevSpeed = 0;
    this.stride = 0;
    this.dead = false;
    this.dieRoll = 0;
    this.diePitch = 0;
    this.pendingDeath = false;
  }

  update(dt: number, _time: number, input: QuadrupedInput): BipedEvent[] {
    const events: BipedEvent[] = [];
    const step = this.gait.update(dt, input);
    if (step) events.push(step);
    if (this.pendingDeath) {
      events.push({ type: 'died' });
      this.pendingDeath = false;
    }

    const alive = input.alive ?? !this.dead;
    const config = this.config;
    const accel = dt > 0 ? (input.speed - this.prevSpeed) / dt : 0;
    this.stride += input.speed * dt;

    // 前后倾：加速后仰 + 速度带来的前倾；侧倾：转弯离心 + 受击弹簧。
    let pitchTarget = clamp(-accel * 0.006 - input.speed * 0.004, -0.09, 0.09);
    let rollTarget = clamp(input.yawRate * input.speed * 0.012, -0.1, 0.1);
    let verticalTarget = -Math.min(0.03, input.speed * 0.004);

    if (!alive) {
      pitchTarget = this.diePitch;
      rollTarget = this.dieRoll;
      verticalTarget = 0;
    }

    const pitch = this.springs.pitch.update(pitchTarget, dt);
    const roll = this.springs.roll.update(rollTarget, dt);
    const vertical = this.springs.vertical.update(verticalTarget, dt);

    // 重心左右摆：频率取步频的一半（一步一摆），幅度随速度增大。
    const swayPhase = this.stride * Math.PI * 1.1;
    const swayTarget = alive ? Math.sin(swayPhase) * Math.min(0.035, input.speed * 0.012) : 0;
    const sway = this.springs.sway.update(swayTarget, dt);
    const bob = alive ? Math.abs(Math.sin(swayPhase)) * Math.min(0.02, input.speed * 0.006) : 0;

    this.model.group.position.copy(input.position);
    this.model.group.rotation.y = input.yaw;

    const hips = this.torso.hips;
    const standY = config.stand + vertical - (input.crouch ?? 0) - bob;
    if (hips) {
      hips.position.set(sway, standY, 0);
      hips.rotation.set(pitch, 0, roll);
    }

    this.applyTorso(input, alive);
    if (alive) this.applyLegs(input, standY, sway, pitch, roll);
    else this.relaxLegs();
    this.applyArms(input, alive);

    this.prevSpeed = input.speed;
    return events;
  }

  /** 受击冲量：`lateral` 侧向、`forward` 前后，`damage` 只做缩放。 */
  damageImpulse(lateral: number, forward: number, damage: number): void {
    const strength = Math.min(1.6, damage / 28);
    this.springs.sway.impulse(lateral * 1.2 * strength);
    this.springs.roll.impulse(-lateral * 2.6 * strength);
    this.springs.pitch.impulse(forward * 2.2 * strength);
    this.springs.vertical.impulse(-0.4 * strength);
  }

  recoil(amount = 1): void {
    this.springs.pitch.impulse(amount * 0.8);
  }

  kill(roll = 0.5, pitch = 0.1): void {
    this.dead = true;
    this.dieRoll = roll;
    this.diePitch = pitch;
    this.pendingDeath = true;
    this.springs.roll.impulse(roll * 2.4);
    this.springs.pitch.impulse(pitch * 2);
  }

  /** 上身：脊柱分摊扭转，胸随瞄准偏一点，头单独朝向（点头不带上身）。 */
  private applyTorso(input: QuadrupedInput, alive: boolean): void {
    const swing = alive ? Math.sin(this.stride * Math.PI * 1.1) * Math.min(0.22, input.speed * 0.06) : 0;
    const aimYaw = input.aimYaw ?? 0;
    const spine = this.torso.spine;
    if (spine) spine.rotation.set(0, -swing * 0.4, 0);
    const chest = this.torso.chest;
    if (chest) chest.rotation.set((input.aimPitch ?? 0) * 0.25, -swing * 0.6 + aimYaw * 0.5, 0);
    const head = this.torso.head;
    if (head) head.rotation.set(input.headPitch ?? 0, (input.headYaw ?? 0) - aimYaw * 0.5, 0);
  }

  /** 手臂与同侧腿反相；没有手臂骨（纯腿模型）时整段跳过。 */
  private applyArms(input: QuadrupedInput, alive: boolean): void {
    const amplitude = this.config.armSwing ?? 0.5;
    if (this.arms.length === 0 || amplitude === 0) return;
    const cycle = Math.sin(this.stride * Math.PI * 1.1);
    const scale = alive ? clamp(input.speed / 2.2, 0, 1) : 0;
    for (let i = 0; i < this.arms.length; i++) {
      const arm = this.arms[i];
      // i=0 是左腿同侧的左臂：同侧腿向前时手臂向后，所以取负号。
      const swing = cycle * amplitude * scale * (i === 0 ? -1 : 1);
      const idle = alive ? 0 : 0.6;
      if (arm.upperarm) arm.upperarm.rotation.set(swing - idle * 0.5, 0, (i === 0 ? 1 : -1) * 0.08);
      if (arm.forearm) arm.forearm.rotation.set(-0.25 - Math.max(0, swing) * 0.6 - idle, 0, 0);
    }
  }

  /** 死亡：腿收回一点再交给骨盆弹簧带倒，避免两条直腿插在地里。 */
  private relaxLegs(): void {
    for (const leg of this.legs) {
      if (leg.thigh) leg.thigh.rotation.set(0.25, 0, 0);
      if (leg.shin) leg.shin.rotation.set(-0.5, 0, 0);
      if (leg.foot) leg.foot.rotation.set(0.2, 0, 0);
    }
  }

  private applyLegs(
    input: QuadrupedInput,
    standY: number,
    bodySway: number,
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
    const l0 = config.hipOffset ?? 0.02;
    const legs = config.gait.legs;

    for (let i = 0; i < legs.length; i++) {
      const foot = this.feet[i].position;
      const fx = foot.x - input.position.x;
      const fy = foot.y + config.footHeight * 0.5 - input.position.y;
      const fz = foot.z - input.position.z;

      const lateral = fx * cosYaw - fz * sinYaw - bodySway;
      const height = fy - standY;
      const forward = fx * sinYaw + fz * cosYaw;

      const pitchedY = height * cosPitch + forward * sinPitch;
      const pitchedZ = -height * sinPitch + forward * cosPitch;
      const rolledX = lateral * cosRoll + pitchedY * sinRoll;
      const rolledY = -lateral * sinRoll + pitchedY * cosRoll;

      const leg = legs[i];
      solveLegIK(
        this.solution,
        rolledX - leg.side * config.hipX,
        rolledY,
        pitchedZ - leg.footZ,
        leg.side,
        l0,
        config.L1,
        config.L2 - config.footHeight * 0.5,
      );

      const bones = this.legs[i];
      // 髋只有一根骨：外摆落到 z 上、屈伸落到 x 上，比四足少一个 abd 骨。
      if (bones.thigh) bones.thigh.rotation.set(this.solution.hip, 0, this.solution.abd);
      if (bones.shin) bones.shin.rotation.set(this.solution.knee, 0, 0);
      // 脚掌摆平：抵消大腿与小腿的合计俯仰，刚性蒙皮的脚板才不会斜插进地面。
      if (bones.foot) bones.foot.rotation.set(-(this.solution.hip + this.solution.knee) - pitch, 0, 0);
      if (bones.toe) bones.toe.rotation.set(0, 0, 0);
    }
  }
}
/**
 * 视图模型装配内核：基准位姿 + 四条反馈轨道的合成器。
 *
 * 本类引擎无关：它只维护数值位姿与轨道状态，不持有 THREE 对象。
 * 项目侧适配层把 `compose()` 产出的 ViewPose 写进挂点 Object3D；
 * 外观根节点由项目侧提供并挂载到视图相机下。
 */

import { composeFinalPose, composeRestPose, type RestPoseConfig, type RestPoseResult } from './restPose.js';
import type { FeedbackState, ViewPose, ViewPoseInput, ViewTrackInput } from './types.js';
import { createViewPose, VIEW_POSE_FIELDS } from './types.js';
import { RecoilTrack } from '../tracks/RecoilTrack.js';
import { SwayTrack } from '../tracks/SwayTrack.js';
import { BobTrack } from '../tracks/BobTrack.js';
import { ImpulseTrack, type ImpulseVector } from '../tracks/ImpulseTrack.js';
import type { Track, TrackContext } from '../tracks/Track.js';

/** 视图模型轨道配置（增益/刚度/阻尼），由项目侧按手感注入。 */
export interface ViewmodelTrackOptions {
  readonly recoil?: ConstructorParameters<typeof RecoilTrack>[0];
  readonly sway?: ConstructorParameters<typeof SwayTrack>[0];
  readonly bob?: ConstructorParameters<typeof BobTrack>[0];
  readonly impulse?: ConstructorParameters<typeof ImpulseTrack>[0];
}


/**
 * 视图模型位姿合成器。
 *
 * 数据流：ViewPoseInput → rest 插值 → 四轨差量叠加 → ViewPose。
 * 每帧先 `begin()`，喂入视角角速度等上下文，再 `compose()` 取结果。
 */
export class ViewmodelRig {
  private readonly rest: RestPoseConfig;
  private readonly recoil: RecoilTrack;
  private readonly sway: SwayTrack;
  private readonly bob: BobTrack;
  private readonly impulse: ImpulseTrack;
  private readonly tracks: Track[];

  private readonly restResult: RestPoseResult;
  private readonly final: ViewPose = createViewPose();

  constructor(rest: RestPoseConfig, tracks: ViewmodelTrackOptions = {}) {
    this.rest = rest;
    this.recoil = new RecoilTrack(tracks.recoil);
    this.sway = new SwayTrack(tracks.sway);
    this.bob = new BobTrack(tracks.bob);
    this.impulse = new ImpulseTrack(tracks.impulse);
    this.tracks = [this.recoil, this.sway, this.bob, this.impulse];
    this.restResult = { base: createViewPose(), groupYaw: rest.groupYaw };
  }

  /** 后坐冲量入口（开火路径调用）。 */
  addRecoil(climb: number, yaw: number, kick: number, roll = 0): void {
    this.recoil.addImpulse(climb, yaw, kick, roll);
  }

  /** 动作冲量入口（落地/换弹/战术动作调用）。 */
  addImpulse(impulse: ImpulseVector): void {
    this.impulse.addImpulse(impulse);
  }

  /**
   * 推进一帧并合成最终位姿。
   * @param input 视图位姿输入（视角/混合/模式/补偿/移动/冲刺/重量）。
   * @param dt 本帧时长（秒）。
   * @param track 轨道上下文（角速度/移动/空中/时间）；缺省由位姿输入推导。
   */
  compose(input: ViewPoseInput, dt: number, track?: Partial<ViewTrackInput>): ViewPose {
    this.restResult.base = composeRestPose(input, this.rest).base;
    this.restResult.groupYaw = this.rest.groupYaw;

    const velocity = track?.angularVelocity ?? input.angularVelocity;
    const ctx: TrackContext = {
      dt,
      adsBlend: input.adsBlend,
      moveBlend: input.moveBlend,
      airborne: input.airborne,
      angularVelocity: { x: velocity.pitch, y: velocity.yaw },
      swayWeight: input.swayWeight,
      time: track?.time ?? 0,
    };
    for (const track of this.tracks) track.update(ctx);

    composeFinalPose(
      this.restResult,
      {
        recoil: this.recoil.delta,
        sway: this.sway.delta,
        bob: this.bob.delta,
        impulse: this.impulse.delta,
      },
      this.final,
    );
    return this.final;
  }

  /** 各轨道当前状态快照，供诊断/调试读取。 */
  feedbackState(): FeedbackState {
    return {
      recoil: { ...this.recoil.delta },
      sway: { ...this.sway.delta },
      bob: { ...this.bob.delta },
      impulse: { ...this.impulse.delta },
    };
  }

  /** 清空全部轨道状态与差量。 */
  reset(): void {
    for (const track of this.tracks) track.reset();
    for (const field of VIEW_POSE_FIELDS) this.final[field] = 0;
  }
}

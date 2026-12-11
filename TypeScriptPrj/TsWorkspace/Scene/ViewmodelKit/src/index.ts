/**
 * ViewmodelKit — 第一人称视图模型内核（引擎无关部分）。
 *
 * 三件事：
 * 1. 基准（hip / ADS）位姿插值与瞄具补偿（pose/restPose）；
 * 2. 四条反馈轨道：后坐 / 摆动 / 步行摆 / 动作冲量（tracks）；
 * 3. 视图层节点遍历与通道标记（layer）。
 *
 * 只依赖 `scene-framework` 的数值原语，不 import THREE、不碰 DOM；
 * 项目侧适配层负责把合成出的 ViewPose 写进具体 Object3D。
 */

// ─── 位姿类型与输入 ──────────────────────────────────────────

export type {
  AimMode,
  ClipImpulse,
  FeedbackDelta,
  FeedbackState,
  Vec3Pose,
  ViewPose,
  ViewPoseInput,
  ViewTrackInput,
} from './pose/types.js';
export { VIEW_POSE_FIELDS, createViewPose, writeViewPose, zeroFeedbackDelta } from './pose/types.js';

// ─── 基准位姿合成 ─────────────────────────────────────────────

export type { RestPoseConfig, RestPoseResult } from './pose/restPose.js';
export { composeFinalPose, composeRestPose, ZERO_SPRINT_OFFSET } from './pose/restPose.js';

// ─── 反馈轨道 ─────────────────────────────────────────────────

export type { Track, TrackContext as TrackCtx } from './tracks/Track.js';
export { RecoilTrack } from './tracks/RecoilTrack.js';
export type { RecoilOptions } from './tracks/RecoilTrack.js';
export { SwayTrack } from './tracks/SwayTrack.js';
export type { SwayOptions } from './tracks/SwayTrack.js';
export { BobTrack } from './tracks/BobTrack.js';
export type { BobOptions } from './tracks/BobTrack.js';
export { ImpulseTrack } from './tracks/ImpulseTrack.js';
export type { ImpulseOptions, ImpulseVector } from './tracks/ImpulseTrack.js';
export { SlotTrack } from './tracks/SlotTrack.js';
export type { SlotTrackOptions } from './tracks/SlotTrack.js';

// ─── 装配合成器 ──────────────────────────────────────────────

export { ViewmodelRig } from './pose/ViewmodelRig.js';
export type { ViewmodelTrackOptions } from './pose/ViewmodelRig.js';

// ─── 视图层遍历 ──────────────────────────────────────────────

export type { ViewChannel, ViewLayerPolicy, ViewMaterial, ViewNode } from './layer.js';
export { DEFAULT_VIEW_LAYER_POLICY, channelOf, prepareViewLayer } from './layer.js';

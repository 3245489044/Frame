/**
 * AnimKit — 引擎无关的程序化动画内核。
 *
 * 三件事：把"这一帧该是什么姿态"算成纯数据（PoseComposer）、
 * 把有惯性的标量收敛成"目标 + 冲击"（Channel）、
 * 把定时动作变成关键帧 + 提示点（ClipMachine）。
 *
 * 只依赖 `scene-framework` 的数值原语（clamp / damp / springStep），
 * 对 3D 只以 `TransformTarget` 结构接口接触，不 import THREE、不碰 DOM。
 */

export { Channel } from "./channel.js";
export type { ChannelMode, ChannelOptions } from "./channel.js";

export { PoseComposer, POSE_FIELDS, createPose, writePose } from "./pose.js";
export type { Pose, PoseLayer, TransformTarget, Vec3Like } from "./pose.js";

export { ClipMachine } from "./state.js";
export type {
  Clip,
  ClipCue,
  ClipCueEvent,
  ClipFrame,
  ClipKeyframe,
  PlayOptions,
} from "./state.js";

export { curves } from "./motion.js";
export type { Curve } from "./motion.js";

/**
 * ViewCameraKit — 第一人称双相机分层内核（引擎无关部分）。
 *
 * 三件事：
 * 1. 主/视图相机位姿与投影快照契约（rig/types）；
 * 2. 双相机装配、图层隔离、FOV 跟随策略（rig/ViewCameraRig）；
 * 3. 视图层灯光与雾/环境策略契约（rig/lighting）。
 *
 * 不创建 THREE 相机、不碰渲染器；适配层把状态写进 PerspectiveCamera。
 */

// ─── 类型与策略 ──────────────────────────────────────────────

export type {
  CameraPose,
  ProjectionCheck,
  ProjectionParams,
  ViewCameraRigConfig,
  ViewFovPolicy,
} from './rig/types.js';
export {
  checkProjectionConsistency,
  DEFAULT_VIEW_CAMERA_CONFIG,
  viewProjection,
} from './rig/types.js';

// ─── 装配内核 ────────────────────────────────────────────────

export { ViewCameraRig } from './rig/ViewCameraRig.js';
export type { RigCamera, ViewLightEntry } from './rig/ViewCameraRig.js';

// ─── 灯光 / 雾策略 ──────────────────────────────────────────

export type { ViewLightConfig, ViewLightingPolicy, ViewLightRole } from './rig/lighting.js';
export { DEFAULT_VIEW_LIGHTING_POLICY, groupByRole } from './rig/lighting.js';

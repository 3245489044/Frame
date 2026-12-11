/**
 * 双相机分层装配内核（引擎无关部分）。
 *
 * 职责：
 * - 维护主相机位姿与投影快照；
 * - 按策略推导视图相机投影（FOV 跟随 / 固定）；
 * - 记录图层掩码与视图灯光挂载契约。
 *
 * 不创建 THREE 相机、不碰渲染器；项目侧适配层把这里的状态写进
 * PerspectiveCamera，并完成父子挂载与图层标记。
 */

import {
  checkProjectionConsistency,
  DEFAULT_VIEW_CAMERA_CONFIG,
  viewProjection,
  type CameraPose,
  type ProjectionCheck,
  type ProjectionParams,
  type ViewCameraRigConfig,
} from './types.js';

/** 可挂载灯光的最小相机结构（与 THREE.PerspectiveCamera 兼容）。 */
export interface RigCamera {
  layers: { set(mask: number): void; enable(mask: number): void; mask: number };
  add(...objects: { layers: { set(mask: number): void } }[]): void;
}

/** 视图灯光条目：灯光对象 + 图层掩码。 */
export interface ViewLightEntry {
  readonly light: { layers: { set(mask: number): void } };
  readonly layerMask: number;
}

export class ViewCameraRig {
  private readonly config: ViewCameraRigConfig;
  private mainPose: CameraPose;
  private readonly viewLights: ViewLightEntry[] = [];

  constructor(config: Partial<ViewCameraRigConfig> = {}) {
    this.config = { ...DEFAULT_VIEW_CAMERA_CONFIG, ...config };
    this.mainPose = {
      x: 0, y: 0, z: 0,
      yaw: 0, pitch: 0, roll: 0,
      fov: 74, aspect: 1, near: 0.08, far: 900,
    };
  }

  /** 写入主相机位姿与投影；每帧由玩家状态装配后调用。 */
  syncMainPose(pose: CameraPose): void {
    this.mainPose = { ...pose };
  }

  /** 主相机当前投影快照。 */
  mainProjection(): ProjectionParams {
    const { fov, aspect, near, far } = this.mainPose;
    return { fov, aspect, near, far };
  }

  /** 视图相机投影（按 FOV 策略推导）。 */
  viewProjection(): ProjectionParams {
    return viewProjection(this.mainProjection(), this.config);
  }

  /** 主相机位姿快照（适配层写回相机用）。 */
  mainPoseSnapshot(): CameraPose {
    return { ...this.mainPose };
  }

  /** 注册视图层灯光；图层掩码由装配契约保证隔离。 */
  attachViewLight(light: { layers: { set(mask: number): void } }): void {
    this.viewLights.push({ light, layerMask: this.config.viewLayerMask });
  }

  /** 已注册的视图灯光条目。 */
  lights(): readonly ViewLightEntry[] {
    return this.viewLights;
  }

  /** 图层掩码配置。 */
  layerMasks(): { main: number; view: number } {
    return { main: this.config.mainLayerMask, view: this.config.viewLayerMask };
  }

  /** 窗口尺寸变化时更新宽高比。 */
  resize(aspect: number): void {
    this.mainPose.aspect = aspect;
  }

  /** 主/视图相机投影一致性对照（诊断用）。 */
  checkProjection(): ProjectionCheck {
    return checkProjectionConsistency(this.mainProjection(), this.viewProjection());
  }
}

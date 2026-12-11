/**
 * 双相机分层契约：主相机（世界，layer 0）与视图相机（第一人称，layer 1）。
 *
 * 本模块定义引擎无关的相机状态结构与同步规则；
 * 具体 PerspectiveCamera 由项目侧适配层创建并挂载。
 */

/** 相机位姿快照（位置 + 欧拉旋转 + 投影参数）。字段可写，装配器复用缓冲。 */
export interface CameraPose {
  x: number;
  y: number;
  z: number;
  /** 绕 Y 偏航（弧度）。 */
  yaw: number;
  /** 绕 X 俯仰（弧度）。 */
  pitch: number;
  /** 绕 Z 滚转（弧度），纯视觉反馈。 */
  roll: number;
  /** 视野角（度）。 */
  fov: number;
  /** 宽高比。 */
  aspect: number;
  /** 近裁剪面（米）。 */
  near: number;
  /** 远裁剪面（米）。 */
  far: number;
}

/** 相机投影参数（不含位姿）。 */
export interface ProjectionParams {
  readonly fov: number;
  readonly aspect: number;
  readonly near: number;
  readonly far: number;
}

/** 视图相机跟随策略：主相机 FOV 是否联动到视图相机。 */
export type ViewFovPolicy = 'fixed' | 'followMain';

/** 双相机装配配置。 */
export interface ViewCameraRigConfig {
  /** 主相机图层掩码（默认 0）。 */
  readonly mainLayerMask: number;
  /** 视图相机图层掩码（默认 1）。 */
  readonly viewLayerMask: number;
  /** 视图相机固定 FOV（度，fixed 策略下使用）。 */
  readonly viewFixedFov: number;
  /** 视图相机近裁剪面（米）。 */
  readonly viewNear: number;
  /** 视图相机远裁剪面（米）。 */
  readonly viewFar: number;
  /** FOV 跟随策略。 */
  readonly fovPolicy: ViewFovPolicy;
}

export const DEFAULT_VIEW_CAMERA_CONFIG: ViewCameraRigConfig = {
  mainLayerMask: 0,
  viewLayerMask: 1,
  viewFixedFov: 54,
  viewNear: 0.01,
  viewFar: 10,
  fovPolicy: 'followMain',
};

/** 视图相机投影结果：按策略给出 FOV。 */
export function viewProjection(
  main: ProjectionParams,
  config: ViewCameraRigConfig,
): ProjectionParams {
  const fov = config.fovPolicy === 'followMain' ? main.fov : config.viewFixedFov;
  return {
    fov,
    aspect: main.aspect,
    near: config.viewNear,
    far: config.viewFar,
  };
}

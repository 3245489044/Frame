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

/** 投影一致性对照结果（主/视图相机逐项差值）。 */
export interface ProjectionCheck {
  /** FOV 差值（度）；followMain 策略下应为 0。 */
  readonly fovDelta: number;
  /** aspect 差值；视图相机应跟随主相机。 */
  readonly aspectDelta: number;
  /** 近裁剪面差值（米）；视图相机近裁剪面通常更近。 */
  readonly nearDelta: number;
  /** 远裁剪面差值（米）；视图相机远裁剪面通常更短。 */
  readonly farDelta: number;
  /** 视图相机近裁剪面是否在主相机近裁剪面之内（near > 0 且不越过主相机）。 */
  readonly nearInsideMain: boolean;
  /** 视图相机远裁剪面是否不超出主相机远裁剪面。 */
  readonly farInsideMain: boolean;
}

/**
 * 投影一致性诊断：对照主/视图相机的 FOV、aspect、近远裁剪面。
 * 纯数值比较，不接触 THREE 相机；供调试/门禁检查"主视图相机投影口径"。
 * @param main 主相机投影。
 * @param view 视图相机投影。
 */
export function checkProjectionConsistency(
  main: ProjectionParams,
  view: ProjectionParams,
): ProjectionCheck {
  return {
    fovDelta: view.fov - main.fov,
    aspectDelta: view.aspect - main.aspect,
    nearDelta: view.near - main.near,
    farDelta: view.far - main.far,
    nearInsideMain: view.near > 0 && view.near <= main.near,
    farInsideMain: view.far <= main.far,
  };
}

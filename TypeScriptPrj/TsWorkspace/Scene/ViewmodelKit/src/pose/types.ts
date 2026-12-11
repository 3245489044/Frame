/**
 * 视图模型位姿基础类型：引擎无关的数值结构，不接触 THREE。
 *
 * 框架只负责把"基准 + 反馈轨道"合成成一份纯数据位姿；
 * 项目侧适配层再把这份数据写进具体的 Object3D。
 */

/** 位置/旋转三分量，与 THREE 结构兼容。 */
export interface Vec3Pose {
  x: number;
  y: number;
  z: number;
}

/**
 * 一份完整视图位姿：位移三分量 + 欧拉旋转三分量（小角度近似相加）。
 * 旋转按绕 X/Y/Z 顺序的欧拉角理解；单层角速度保持小角度时可直接叠加。
 * 字段可写：合成器每帧复用内部缓冲直接赋值。
 */
export interface ViewPose {
  x: number;
  y: number;
  z: number;
  rx: number;
  ry: number;
  rz: number;
}

export const VIEW_POSE_FIELDS: readonly (keyof ViewPose)[] = [
  'x', 'y', 'z',
  'rx', 'ry', 'rz',
];

/** 瞄准模式：腰射 / 机瞄或瞄具 ADS / 镜内 scoped。 */
export type AimMode = 'hip' | 'ads' | 'scoped';

/**
 * 视图位姿输入状态，由项目侧从玩家/武器状态装配。
 * 框架不解释这些量的来源，只做插值与轨道合成。
 */
export interface ViewPoseInput {
  /** 偏航角（弧度）。 */
  readonly yaw: number;
  /** 俯仰角（弧度）。 */
  readonly pitch: number;
  /** 视觉滚转（弧度）；纯反馈，不进弹道。 */
  readonly roll: number;
  /** 0 = 腰射，1 = 完全 ADS；由项目侧插值后传入。 */
  readonly adsBlend: number;
  /** 当前瞄准模式。 */
  readonly aimMode: AimMode;
  /** 配件几何补偿：瞄具光轴相对枪管的抬升（米）。 */
  readonly sightHeight: number;
  /** 步行/移动系数 0..1；驱动步行摆收敛。 */
  readonly moveBlend: number;
  /** 空中状态：增强扩散与悬空摆动。 */
  readonly airborne: boolean;
  /** 冲刺压低程度 0..1：1 = 枪压到腰侧，0 = 回到视线前。 */
  readonly sprintBlend: number;
  /** 摆动重量系数（1 = 标准）；配件越重摆动越大。 */
  readonly swayWeight: number;
  /** 视角角速度（弧度/秒）：yaw 左右、pitch 俯仰。 */
  readonly angularVelocity: { yaw: number; pitch: number };
  /**
   * 摆动目标值（弧度/米，已含重量与 ADS 收敛）；给定时摆动轨道按目标 damp，
   * 不再由角速度反推。未给则轨道继续消费 `angularVelocity`。
   */
  readonly swayTarget?: { x: number; y: number };
}

/** 反馈轨道的差量结构（位移 + 欧拉旋转）。字段可写，轨道内部复用缓冲。 */
export interface FeedbackDelta {
  x: number;
  y: number;
  z: number;
  rx: number;
  ry: number;
  rz: number;
}

/**
 * 片段 cue 冲量：把换弹/拉栓/落地等动作的冲击量统一成一份结构，
 * 由装配内核按分量路由到后坐弹簧（俯仰/横滚）与动作冲量（后推/位移）。
 * 分量可缺省，缺省分量按 0 处理，避免项目侧按轨道名字分叉写映射。
 */
export interface ClipImpulse {
  /** 后坐上抬（弧度）：进后坐俯仰弹簧。 */
  readonly pitch?: number;
  /** 后坐横滚（弧度）：进后坐横滚弹簧。 */
  readonly roll?: number;
  /** 后坐左右（弧度）：进后坐偏航弹簧。 */
  readonly yaw?: number;
  /** 后推（米）：进动作冲量 z 通道；其余位移分量走动作冲量。 */
  readonly push?: number;
  /** 侧向位移（米）：进动作冲量 x 通道。 */
  readonly x?: number;
  /** 垂直位移（米）：进动作冲量 y 通道。 */
  readonly y?: number;
}

/** 反馈轨道上下文：把项目侧状态收窄成轨道需要的量。 */
export interface ViewTrackInput {
  /** 视角角速度：yaw（左右）、pitch（俯仰），弧度/秒。 */
  readonly angularVelocity: { yaw: number; pitch: number };
  /** 0..1 瞄准混合。 */
  readonly adsBlend: number;
  /** 0..1 移动系数。 */
  readonly moveBlend: number;
  /** 空中状态。 */
  readonly airborne: boolean;
  /** 摆动重量系数（1 = 标准）。 */
  readonly swayWeight: number;
  /** 播放时间（秒），供步行摆/呼吸相位使用。 */
  readonly time: number;
}


/** 各反馈轨道当前状态快照，供诊断/回放读取。 */
export interface FeedbackState {
  readonly recoil: FeedbackDelta;
  readonly sway: FeedbackDelta;
  readonly bob: FeedbackDelta;
  readonly impulse: FeedbackDelta;
  readonly slots: Readonly<Record<string, { amount: number }>>;
}

/** 零位反馈差量。 */
export function zeroFeedbackDelta(): FeedbackDelta {
  return { x: 0, y: 0, z: 0, rx: 0, ry: 0, rz: 0 };
}

export function createViewPose(): ViewPose {
  return { x: 0, y: 0, z: 0, rx: 0, ry: 0, rz: 0 };
}

/** 把 source 出现过的字段写进 out（未出现的字段保持原值）。 */
export function writeViewPose(out: ViewPose, source: Partial<ViewPose>): ViewPose {
  for (const field of VIEW_POSE_FIELDS) {
    const value = source[field];
    if (value !== undefined) out[field] = value;
  }
  return out;
}

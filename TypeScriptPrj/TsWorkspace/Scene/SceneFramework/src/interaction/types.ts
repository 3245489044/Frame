/**
 * InteractionKit — 通用场景交互内核（SceneFramework 的纯核心之一）。
 *
 * 这一层只回答三个问题：够不够近、看没看准、按住多久。
 * 不依赖 THREE / DOM，也不认识"箱子、门、撤离点"——
 * 业务语义全部由 kind 字段交给产品侧的 handler 解释。
 */

export interface InteractionPoint {
  readonly x: number;
  readonly z: number;
}

export type InteractionMode = "press" | "hold";

/** hold 被打断后的进度处理：立即清零，或按秒衰减。 */
export type CancelPolicy = "reset" | "decay";

export interface InteractionSpec {
  /** 全局唯一；约定 `kind:业务 id`，方便日志与测试定位。 */
  id: string;
  /** 业务分类；框架不解释，只用来找 handler。 */
  kind: string;
  /** 站位点：玩家水平距离进到 radius 以内才算"到了跟前"。 */
  anchor: InteractionPoint;
  /** 观察中心：朝向与视线判定打到这里，而不是站位点。 */
  focus: InteractionPoint;
  /** 进入交互范围（米）。 */
  radius: number;
  /** 同帧多目标的仲裁权重：大者优先；同权按距离近者优先。 */
  priority: number;
  mode: InteractionMode;
  /** hold 完成所需秒数；press 忽略。 */
  holdSeconds: number;
  cancelPolicy: CancelPolicy;
  /** decay 模式下每秒衰减的进度，与 holdSeconds 同单位。 */
  decayPerSecond: number;
  /** 朝向判定阈值：aim · direction ≥ facingDot。 */
  facingDot: number;
  /** 视线/朝向判定的最大水平距离；Infinity 表示只由 radius 管站距。 */
  aimDistance: number;
  /**
   * 是否要求视线可达，默认 true。
   * 门、帘子这类"自己就是遮挡物"的目标要关掉：射线会先撞到它自己，
   * 永远报 blocked-los，交互反而打不开。
   */
  requiresLineOfSight?: boolean;
  /** 未对准时的提示；null 表示静默。 */
  facingPrompt: string | null;
  /** 视线被挡时的提示；null 表示静默。 */
  blockedPrompt: string | null;
  /** 是否把读条推给上层 UI（interactionProgress）。 */
  progressBar: boolean;
  /** false 时不参与仲裁：断电、已破坏、已收空等。 */
  enabled: boolean;
}

export interface InteractionEntry<P> {
  readonly spec: InteractionSpec;
  readonly payload: P;
}

/** 一帧的观察者状态；由产品层把玩家/相机/物理折算成这个纯数据视图。 */
export interface InteractionView {
  /** 观察者水平位置。 */
  readonly x: number;
  readonly z: number;
  /** 水平朝向；未瞄准时传 (0, 0)。 */
  readonly aimX: number;
  readonly aimZ: number;
  /** 视线是否可达；是否穿墙由调用方的物理决定。 */
  canSee(focus: InteractionPoint): boolean;
}

export type FocusStatus = "ready" | "blocked-facing" | "blocked-los";

export interface FocusResult<P> {
  readonly entry: InteractionEntry<P>;
  readonly status: FocusStatus;
  readonly distance: number;
}

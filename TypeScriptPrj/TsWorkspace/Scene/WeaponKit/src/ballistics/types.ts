/**
 * 弹道基础类型：引擎无关的数值结构。
 *
 * 框架只解析"瞄准方向 + 扩散 + 抖动 + 几何对齐"，
 * 命中判定、伤害分型、敌人类型全部由项目侧回调注入。
 */

import type { Vec3 } from 'scene-framework';

export type { Vec3 };

/** 瞄准状态：眼位、方向、模式与移动/空中状态，由项目侧算好传入。 */
export interface AimState {
  /** 相机眼位（世界坐标）。 */
  readonly origin: Vec3;
  /** 归一化瞄准方向（世界坐标）。 */
  readonly direction: Vec3;
  /** 0 = 腰射，1 = ADS。 */
  readonly adsBlend: number;
  /** 是否移动中。 */
  readonly moving: boolean;
  /** 是否空中。 */
  readonly airborne: boolean;
  /** 是否蹲伏；蹲伏对基础扩散做乘法收敛。 */
  readonly crouched: boolean;
}

/** 弹道数值配置（扩散/bloom/射程口径），由项目侧武器/配件配置装配。 */
export interface BallisticsConfig {
  /** 腰射基础扩散（弧度，半角）。 */
  readonly spreadHip: number;
  /** ADS 基础扩散（弧度，半角）。 */
  readonly spreadAds: number;
  /** 移动腰射附加扩散（弧度）。 */
  readonly spreadMoveHip: number;
  /** 移动 ADS 附加扩散（弧度）。 */
  readonly spreadMoveAds: number;
  /** 空中扩散（弧度）。 */
  readonly spreadAir: number;
  /** 蹲伏扩散倍率（1 = 不修正）。 */
  readonly crouchScale: number;
  /** 每次开火 bloom 增益（弧度）。 */
  readonly bloomGain: number;
  /** 腰射 bloom 上限（弧度）。 */
  readonly bloomMaxHip: number;
  /** ADS bloom 上限（弧度）。 */
  readonly bloomMaxAds: number;
  /** bloom 每秒衰减系数。 */
  readonly bloomDecay: number;
  /** 有效射程（米）。 */
  readonly range: number;
}

/** 武器几何模型：光轴、枪管、枪口局部坐标，由外观层提供。 */
export interface WeaponGeometry {
  /** 枪管轴线方向（模型局部坐标，归一化）。 */
  readonly boreAxis: Vec3;
  /** 枪口局部坐标（模型局部坐标）。 */
  readonly muzzleLocal: Vec3;
  /** 瞄具光轴相对枪管的抬升（米）。 */
  readonly sightHeight: number;
}

/** 一次扳机的弹丸排布（扇面角度由武器 pattern 给出，框架只负责均分与扰动）。 */
export interface PelletPattern {
  /** 单次扳机的弹丸数（霰弹 >1，普通枪械为 1）。 */
  readonly pelletCount: number;
  /** 扇面总角度（弧度）；单发为 0。 */
  readonly totalArc: number;
}

/** 一次开火批次的结算输入（词条/伤害/状态由项目侧解析，框架只给方向与扩散）。 */
export interface FireShotSpec {
  /** 归一化方向（世界坐标）。 */
  readonly dir: Vec3;
  /** 有效射程（米）。 */
  readonly range: number;
}

/** 一发子弹的解析射线。 */
export interface ShotRay {
  /** 射线起点（世界坐标）。 */
  readonly origin: Vec3;
  /** 归一化方向（世界坐标）。 */
  readonly direction: Vec3;
  /** 枪口世界位置（弹丸出生点）。 */
  readonly muzzle: Vec3;
  /** 有效距离（米）。 */
  readonly distance: number;
}

/** 命中结果端口：框架不认识敌人，只把查询结果结构回传给项目侧。 */
export interface HitResult {
  /** 命中点（世界坐标）。 */
  readonly point: Vec3;
  /** 命中距离（米）。 */
  readonly distance: number;
  /** 部位标签（由项目侧解释，如 head/chest/limb）。 */
  readonly part: string;
  /** 伤害倍率（项目侧结算）。 */
  readonly damageMul: number;
  /** 命中目标句柄（不透明标识，原样回传）。 */
  readonly target: unknown;
}

/**
 * 命中查询回调：框架给起点/方向/距离，项目回写命中结果。
 * 返回空数组表示未命中。
 */
export type HitResolver = (
  origin: Vec3,
  direction: Vec3,
  distance: number,
) => readonly HitResult[];

/**
 * 瞄准线—枪管—枪口几何对齐。
 *
 * 框架维护两条路径的明确关系：
 * - 命中射线：从相机眼位沿瞄准方向解析（ADS 时瞄准线对齐瞄具光轴）；
 * - 弹丸出生点：由武器挂点世界矩阵把枪口局部坐标换算到世界坐标。
 *
 * 本模块只做坐标变换与几何契约，不做命中查询；世界矩阵由项目侧适配层提供。
 */

import type { Vec3 } from 'scene-framework';
import type { WeaponGeometry, ShotRay } from './types.js';

/** 可提供世界矩阵/局部坐标变换的最小接口（与 THREE.Object3D 兼容）。 */
export interface WorldTransform {
  /** 局部坐标 → 世界坐标。 */
  localToWorld(local: Vec3): Vec3;
}

/** 向量减法。 */
export function sub(a: Vec3, b: Vec3): Vec3 {
  return { x: a.x - b.x, y: a.y - b.y, z: a.z - b.z };
}

/** 向量缩放。 */
export function scale(a: Vec3, s: number): Vec3 {
  return { x: a.x * s, y: a.y * s, z: a.z * s };
}

/** 归一化；零向量返回前向。 */
export function normalizeSafe(a: Vec3): Vec3 {
  const len = Math.hypot(a.x, a.y, a.z);
  if (len < 1e-12) return { x: 0, y: 0, z: -1 };
  return { x: a.x / len, y: a.y / len, z: a.z / len };
}

/**
 * 由武器挂点变换换算枪口世界坐标。
 * @param geometry 武器几何（枪口局部坐标）。
 * @param mount 挂点世界变换。
 */
export function muzzleWorld(geometry: WeaponGeometry, mount: WorldTransform): Vec3 {
  return mount.localToWorld(geometry.muzzleLocal);
}

/**
 * 组装一条解析射线：起点 = 相机眼位，方向 = 抖动后的瞄准方向，
 * 枪口 = 世界枪口坐标。框架不强制射线起点与枪口重合，二者几何关系在契约中明确。
 */
export function buildShotRay(
  origin: Vec3,
  direction: Vec3,
  muzzle: Vec3,
  distance: number,
): ShotRay {
  return {
    origin: { ...origin },
    direction: normalizeSafe(direction),
    muzzle: { ...muzzle },
    distance,
  };
}

/**
 * 枪管轴线在世界空间的方向（由挂点变换换算 boreAxis）。
 * 用于诊断"瞄准线与枪管是否平行"，不参与默认射线解析。
 */
export function boreWorldDirection(geometry: WeaponGeometry, mount: WorldTransform): Vec3 {
  const origin = mount.localToWorld({ x: 0, y: 0, z: 0 });
  const tip = mount.localToWorld(geometry.boreAxis);
  return normalizeSafe(sub(tip, origin));
}

/** 诊断项：瞄准线、枪管轴线、枪口偏移三者的几何对照结果。 */
export interface ShotGeometryCheck {
  /** 瞄准方向与枪管轴线夹角（弧度）；0 = 完全平行。 */
  readonly boreAngle: number;
  /** 枪口相对瞄准射线起点的偏移向量（世界坐标，米）。 */
  readonly muzzleOffset: Vec3;
  /** 枪口到瞄准射线的最近距离（米）。 */
  readonly muzzleOffsetLength: number;
  /** 瞄准射线起点到枪口的直线距离（米）。 */
  readonly muzzleDistance: number;
}

/**
 * 几何对齐诊断：比较瞄准方向与枪管轴线夹角，并量出枪口相对瞄准射线的偏移。
 * 纯数值计算，不做命中查询；供调试/门禁对照"弹道起点—枪口偏移"。
 * @param aimOrigin 瞄准射线起点（相机眼位）。
 * @param aimDirection 归一化瞄准方向。
 * @param geometry 武器几何（枪管轴线、枪口局部坐标）。
 * @param mount 挂点世界变换。
 */
export function checkShotGeometry(
  aimOrigin: Vec3,
  aimDirection: Vec3,
  geometry: WeaponGeometry,
  mount: WorldTransform,
): ShotGeometryCheck {
  const bore = boreWorldDirection(geometry, mount);
  const muzzle = muzzleWorld(geometry, mount);
  const dir = normalizeSafe(aimDirection);
  const dot = Math.min(1, Math.max(-1, bore.x * dir.x + bore.y * dir.y + bore.z * dir.z));
  const boreAngle = Math.acos(Math.abs(dot));

  const muzzleOffset = sub(muzzle, aimOrigin);
  const along = muzzleOffset.x * dir.x + muzzleOffset.y * dir.y + muzzleOffset.z * dir.z;
  const perpendicular = {
    x: muzzleOffset.x - along * dir.x,
    y: muzzleOffset.y - along * dir.y,
    z: muzzleOffset.z - along * dir.z,
  };
  const muzzleOffsetLength = Math.hypot(perpendicular.x, perpendicular.y, perpendicular.z);
  const muzzleDistance = Math.hypot(muzzleOffset.x, muzzleOffset.y, muzzleOffset.z);

  return { boreAngle, muzzleOffset, muzzleOffsetLength, muzzleDistance };
}

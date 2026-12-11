/**
 * WeaponKit — 武器弹道内核（引擎无关部分）。
 *
 * 三件事：
 * 1. 瞄准状态与弹道数值配置契约（ballistics/types）；
 * 2. 扩散 / bloom 累积衰减 / 圆盘抖动解析（spread / jitter）；
 * 3. 瞄准线—枪管—枪口几何对齐与命中查询端口（geometry / FireControl）。
 *
 * 不含外观模型、不含命中结算；命中判定由项目侧 HitResolver 注入。
 * 只依赖 `scene-framework` 的数值原语，不 import THREE、不碰 DOM。
 */

// ─── 类型与端口 ──────────────────────────────────────────────

export type {
  AimState,
  BallisticsConfig,
  FireShotSpec,
  HitResolver,
  HitResult,
  PelletPattern,
  ShotRay,
  WeaponGeometry,
} from './ballistics/types.js';

// ─── 扩散 / bloom ─────────────────────────────────────────────

export { SpreadResolver } from './ballistics/spread.js';
export type { BloomState, SpreadSample } from './ballistics/spread.js';

// ─── 抖动采样 ────────────────────────────────────────────────

export { jitterDirection, mathRandom } from './ballistics/jitter.js';
export type { JitterOptions, RandomSource } from './ballistics/jitter.js';

// ─── 几何对齐 ────────────────────────────────────────────────

export {
  boreWorldDirection,
  buildShotRay,
  checkShotGeometry,
  muzzleWorld,
  normalizeSafe,
  scale,
  sub,
} from './ballistics/geometry.js';
export type { ShotGeometryCheck, WorldTransform } from './ballistics/geometry.js';

// ─── 开火控制器 ──────────────────────────────────────────────

export { FireControl } from './ballistics/FireControl.js';
export type { FireControlOptions, ShotBatch } from './ballistics/FireControl.js';

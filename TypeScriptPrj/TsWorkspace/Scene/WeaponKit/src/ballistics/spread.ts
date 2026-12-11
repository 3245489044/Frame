/**
 * 扩散与 bloom 状态：基础扩散按模式/移动/空中选取，
 * bloom 随开火累积、随时间衰减，有独立的腰射/ADS 上限。
 *
 * 纯数值、零依赖；不做随机采样（采样在 jitter 层）。
 */

import { clamp } from 'scene-framework';
import type { AimState, BallisticsConfig } from './types.js';

/** bloom 累积状态。 */
export interface BloomState {
  /** 当前 bloom 量（弧度）。 */
  readonly value: number;
}

/** 解析后的本帧扩散量（弧度，半角）。 */
export interface SpreadSample {
  /** 基础扩散。 */
  readonly base: number;
  /** 当前 bloom。 */
  readonly bloom: number;
  /** 合计扩散半角。 */
  readonly total: number;
}

export class SpreadResolver {
  private bloom = 0;
  private lastConfig: BallisticsConfig | null = null;

  /** 记录当前配置（上限/增益/衰减口径以配置为准）。 */
  configure(config: BallisticsConfig): void {
    this.lastConfig = config;
  }

  /** 每帧衰减 bloom；衰减口径与项目配置的 `bloomDecay` 同源。 */
  update(dt: number): void {
    if (this.bloom <= 0 || dt <= 0 || !this.lastConfig) return;
    this.bloom = Math.max(0, this.bloom - this.lastConfig.bloomDecay * dt);
  }

  /** 一次开火叠加 bloom；按 ADS/腰射取对应上限。 */
  addBloom(adsBlend: number): number {
    const config = this.lastConfig;
    if (!config) return this.bloom;
    const max = adsBlend >= 0.5 ? config.bloomMaxAds : config.bloomMaxHip;
    this.bloom = clamp(this.bloom + config.bloomGain, 0, max);
    return this.bloom;
  }

  /** 选取本帧基础扩散。 */
  private baseSpread(aim: AimState, config: BallisticsConfig): number {
    let spread = aim.adsBlend >= 0.5 ? config.spreadAds : config.spreadHip;
    if (aim.moving) spread += aim.adsBlend >= 0.5 ? config.spreadMoveAds : config.spreadMoveHip;
    if (aim.airborne) spread += config.spreadAir;
    return spread * (aim.crouched ? config.crouchScale : 1);
  }

  /** 采样本帧扩散：基础 + bloom。 */
  sample(aim: AimState): SpreadSample {
    const config = this.lastConfig;
    if (!config) return { base: 0, bloom: 0, total: 0 };
    const base = this.baseSpread(aim, config);
    const bloom = this.bloom;
    return { base, bloom, total: base + bloom };
  }

  /** 读取当前 bloom 状态。 */
  bloomState(): BloomState {
    return { value: this.bloom };
  }

  /** 清空 bloom。 */
  reset(): void {
    this.bloom = 0;
  }
}

/**
 * 开火控制器：状态推进 + 射线批次解析 + 命中查询端口。
 *
 * 职责边界：
 * - 框架：扩散/bloom/抖动、射线与枪口几何、按发解析；
 * - 项目侧：武器数值配置、命中判定与伤害结算、弹丸表现。
 *
 * 本类不持有外观模型、不持有相机；输入全部是结构化状态与回调。
 */

import { SpreadResolver } from './spread.js';
import { jitterDirection, type RandomSource } from './jitter.js';
import { buildShotRay, muzzleWorld, type WorldTransform } from './geometry.js';
import type {
  AimState,
  BallisticsConfig,
  HitResolver,
  HitResult,
  ShotRay,
  WeaponGeometry,
} from './types.js';

/** 开火控制器配置。 */
export interface FireControlOptions {
  /** 随机源，默认 Math.random。 */
  readonly random?: RandomSource;
}

/** 一次开火解析出的批次。 */
export interface ShotBatch {
  readonly rays: readonly ShotRay[];
  /** 命中查询结果（按发对应；项目侧 resolver 填充）。 */
  readonly hits: readonly HitResult[];
}

export class FireControl {
  private readonly spread: SpreadResolver;
  private readonly random: RandomSource;
  private resolver: HitResolver | null = null;
  private config: BallisticsConfig | null = null;

  constructor(options: FireControlOptions = {}) {
    this.spread = new SpreadResolver();
    this.random = options.random ?? { next: () => Math.random() };
  }

  /** 注册命中查询回调（项目侧实现）。 */
  setResolver(resolver: HitResolver): void {
    this.resolver = resolver;
  }

  /** 注入武器弹道配置（每次切枪/改配件时更新）。 */
  configure(config: BallisticsConfig): void {
    this.config = config;
    this.spread.configure(config);
  }

  /** 每帧推进：衰减 bloom。 */
  update(dt: number): void {
    this.spread.update(dt);
  }

  /**
   * 解析一次开火的射线批次。
   * @param aim 瞄准状态（眼位/方向/模式/移动/空中）。
   * @param geometry 武器几何（枪管/枪口/瞄具高度）。
   * @param mount 挂点世界变换（换算枪口坐标）。
   * @param pelletCount 弹丸数（霰弹 >1，普通枪械为 1）。
   */
  fire(aim: AimState, geometry: WeaponGeometry, mount: WorldTransform, pelletCount = 1): ShotBatch {
    const config = this.config;
    if (!config) return { rays: [], hits: [] };

    this.spread.addBloom(aim.adsBlend);
    const sample = this.spread.sample(aim);
    const muzzle = muzzleWorld(geometry, mount);

    const rays: ShotRay[] = [];
    const hits: HitResult[] = [];

    for (let i = 0; i < Math.max(1, pelletCount); i++) {
      const direction = jitterDirection(aim.direction, sample.total, this.random);
      const ray = buildShotRay(aim.origin, direction, muzzle, config.range);
      rays.push(ray);

      if (this.resolver) {
        hits.push(...this.resolver(ray.origin, ray.direction, ray.distance));
      }
    }

    return { rays, hits };
  }

  /** 读取当前扩散/bloom 采样（诊断/UI 用）。 */
  sampleSpread(aim: AimState) {
    return this.spread.sample(aim);
  }

  /** 当前 bloom 量（弧度）；项目侧槽位可直读，避免另存一份。 */
  currentBloom(): number {
    return this.spread.bloomState().value;
  }

  /** 清空 bloom 与状态。 */
  reset(): void {
    this.spread.reset();
  }
}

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
  FireShotSpec,
  HitResolver,
  HitResult,
  PelletPattern,
  ShotRay,
  Vec3,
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
  /** 框架解析出的每发方向与射程；词条/伤害/状态由项目侧结算。 */
  readonly shots: readonly FireShotSpec[];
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
   * @param pattern 弹丸数与扇面排布（单发弧长 0）。
   */
  fire(aim: AimState, geometry: WeaponGeometry, mount: WorldTransform, pattern: PelletPattern): ShotBatch {
    const config = this.config;
    if (!config) return { rays: [], shots: [], hits: [] };

    this.spread.addBloom(aim.adsBlend);
    const sample = this.spread.sample(aim);
    const muzzle = muzzleWorld(geometry, mount);

    const rays: ShotRay[] = [];
    const shots: FireShotSpec[] = [];
    const hits: HitResult[] = [];
    const count = Math.max(1, pattern.pelletCount);

    for (let i = 0; i < count; i++) {
      // 扇面均分：单发偏 0；多发从 −半角 到 +半角，端点不重复。
      const yaw = count === 1 ? 0 : pattern.totalArc * (i / (count - 1) - 0.5);
      const fanned = yaw === 0 ? aim.direction : yawed(aim.direction, yaw);
      // 扇面之后再叠一层圆盘抖动：扇面负责铺开，抖动负责不机械。
      const direction = jitterDirection(fanned, sample.total, this.random);
      const ray = buildShotRay(aim.origin, direction, muzzle, config.range);
      rays.push(ray);
      shots.push({ dir: { ...direction }, range: config.range });

      if (this.resolver) {
        hits.push(...this.resolver(ray.origin, ray.direction, ray.distance));
      }
    }

    return { rays, shots, hits };
  }

  /** 读取当前扩散/bloom 采样（诊断/UI 用）。 */
  sampleSpread(aim: AimState) {
    return this.spread.sample(aim);
  }

  /** 当前 bloom 量（弧度）；项目侧槽位可直读，避免另存一份。 */
  currentBloom(): number {
    return this.spread.bloomState().value;
  }

  /** 采样本帧扩散（基础 + bloom），诊断/准星圈用。 */
  sampleAim(aim: AimState) {
    return this.spread.sample(aim);
  }

  /** 清空 bloom 与状态。 */
  reset(): void {
    this.spread.reset();
  }
}

/** 绕世界 Y 轴偏转（右手系，正角把 +x 转向 +z）；霰弹扇面用它排布每一颗。 */
function yawed(dir: Vec3, radians: number): Vec3 {
  const c = Math.cos(radians);
  const s = Math.sin(radians);
  return { x: dir.x * c + dir.z * s, y: dir.y, z: -dir.x * s + dir.z * c };
}

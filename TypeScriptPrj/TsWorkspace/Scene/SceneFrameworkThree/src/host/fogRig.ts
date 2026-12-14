/**
 * 指数距离雾部件。
 *
 * 持有 `FogExp2` 并挂到场景雾槽；档位开关 / 颜色 / 密度由宿主注入。部件不解析 URL、
 * 不持有关卡场景语义；远景裁撤半径按当前雾密度反推（纯几何换算）。
 */
import * as THREE from 'three';

/** 雾部件装配选项。 */
export interface FogRigOptions {
  /** 初始雾色（不填取中性暗蓝）。 */
  readonly color?: THREE.Color | number;
}

/** 指数距离雾部件。 */
export class FogRig {
  readonly fog: THREE.FogExp2;

  constructor(scene: THREE.Scene, options: FogRigOptions = {}) {
    this.fog = new THREE.FogExp2(options.color ?? 0x16202a, 0);
    scene.fog = this.fog;
  }

  /**
   * 按场景档位配置距离雾。
   * @param enabled 是否起雾；false 时密度归零（保留 Fog 对象，避免反复增删场景雾）。
   * @param color   雾色，对齐天空地平线，保证远景自然融入天空。
   * @param density 指数雾密度（FogExp2 的 density）；0 表示关闭。
   */
  set(enabled: boolean, color: THREE.Color, density: number): void {
    this.fog.color.copy(color);
    this.fog.density = enabled ? density : 0;
  }

  /** 当前雾密度；0 表示关雾。 */
  get density(): number {
    return this.fog.density;
  }

  /**
   * 远景裁撤距离：按当前雾密度反推"雾已吃掉 97% 以上的距离"。
   *
   * `FogExp2` 的透射率是 `exp(-(density·d)²)`，取 3.5 时透射率 ≈ 5e-6；
   * 再夹在 90–320 m 之间——太近会裁掉雾里还看得清的轮廓，太远等于没裁。
   * 雾关掉时返回 0（= 不裁），保证"关雾"这个排障开关同时保留原画面。
   */
  get cullRadius(): number {
    const density = this.fog.density;
    if (!(density > 0)) return 0;
    return THREE.MathUtils.clamp(3.5 / density, 90, 320);
  }

  /** 摘除场景雾槽。雾对象无 GPU 资源，无需额外释放。 */
  dispose(scene: THREE.Scene): void {
    if (scene.fog === this.fog) scene.fog = null;
  }
}

/**
 * 工作室灯光底座部件。
 *
 * 面向 studio 档位（面板 / 模型检视）：半球 / 方向 / 环境光清单装配到场景，可选把
 * `RoomEnvironment` 烘成 PMREM 环境贴图。与太阳直射 + 程序化天空的 sun 口径互斥。
 *
 * 边界：不解析 URL、不持有关卡场景语义；灯光清单与环境开关由宿主注入，缺省取工作室默认三件套。
 */
import * as THREE from 'three';
import { RoomEnvironment } from 'three/examples/jsm/environments/RoomEnvironment.js';
import { createFallbackEnvironment } from './environmentFallback.js';

/** 灯光声明（主光 / 轮廓 / 补光 / 半球光口径，可逐项覆盖）。 */
export interface LightSpec {
  kind: 'hemisphere' | 'directional' | 'ambient';
  color: number;
  intensity: number;
  position?: readonly [number, number, number];
  /** 灯光所在层：0 世界层 / 1 视图层（分层相机用）。 */
  layer?: 0 | 1;
}

/** 工作室灯光底座装配选项。 */
export interface StudioLightRigOptions {
  /** 灯光清单；不填取默认工作室三件套（半球 + 主光 + 冷补光 + 下向补光）。 */
  readonly lights?: readonly LightSpec[];
  /** 是否烘 RoomEnvironment 环境 PMREM（IBL）。 */
  readonly environment?: boolean;
  /** 环境光强度；不填取 1。 */
  readonly environmentIntensity?: number;
}

/** 默认工作室灯光（沿用面板检视口径）。 */
const DEFAULT_LIGHTS: readonly LightSpec[] = [
  { kind: 'hemisphere', color: 0x9fb6cc, intensity: 1.15 },
  { kind: 'directional', color: 0xffffff, intensity: 2.1, position: [2.4, 3.2, -2.2] },
  { kind: 'directional', color: 0x6f8fd6, intensity: 0.9, position: [-2.5, 1.6, 2.8] },
  { kind: 'directional', color: 0xb9c7d8, intensity: 0.55, position: [-1.2, -2.4, 1.4] },
];

/** 方向光投影的小正交视锥（检视台范围小，覆盖参照物料即可）。 */
const SHADOW_FRUSTUM = 2.5;

/** 工作室灯光底座部件。 */
export class StudioLightRig {
  private readonly scene: THREE.Scene;
  private readonly lights: THREE.Light[] = [];
  private environmentTexture: THREE.Texture | null = null;
  /** 环境贴图是否来自兜底（false = PMREM 烘焙成功；true = 已降级 CubeTexture）。 */
  private environmentFallback = false;

  constructor(scene: THREE.Scene, renderer: THREE.WebGLRenderer, options: StudioLightRigOptions = {}) {
    this.scene = scene;
    const lights = options.lights ?? DEFAULT_LIGHTS;

    for (const spec of lights) {
      let node: THREE.Light;
      if (spec.kind === 'hemisphere') {
        node = new THREE.HemisphereLight(spec.color, 0x39424d, spec.intensity);
      } else if (spec.kind === 'ambient') {
        node = new THREE.AmbientLight(spec.color, spec.intensity);
      } else {
        const dir = new THREE.DirectionalLight(spec.color, spec.intensity);
        if (spec.position) dir.position.set(...spec.position);
        dir.castShadow = true;
        dir.shadow.mapSize.set(1024, 1024);
        dir.shadow.camera.left = -SHADOW_FRUSTUM;
        dir.shadow.camera.right = SHADOW_FRUSTUM;
        dir.shadow.camera.top = SHADOW_FRUSTUM;
        dir.shadow.camera.bottom = -SHADOW_FRUSTUM;
        dir.shadow.camera.near = 0.1;
        dir.shadow.camera.far = 10;
        dir.shadow.bias = -0.0002;
        node = dir;
      }
      if (spec.layer !== undefined) node.layers.set(spec.layer);
      scene.add(node);
      this.lights.push(node);
    }

    if (options.environment ?? true) {
      const pmrem = new THREE.PMREMGenerator(renderer);
      try {
        const env = pmrem.fromScene(new RoomEnvironment(), 0.04);
        this.environmentTexture = env.texture;
        this.scene.environment = env.texture;
        this.scene.environmentIntensity = options.environmentIntensity ?? 1;
        this.environmentFallback = false;
      } catch (err) {
        // PMREM 烘焙失败（上下文丢失 / 半浮点 RT 不可用）：退纯色 CubeTexture，金属件保留基础反射。
        console.error('[render] studio PMREM bake failed, fallback to CubeTexture', err);
        this.environmentTexture = createFallbackEnvironment(0x8fa3b8);
        this.scene.environment = this.environmentTexture;
        this.scene.environmentIntensity = options.environmentIntensity ?? 1;
        this.environmentFallback = true;
      } finally {
        pmrem.dispose();
      }
    }
  }

  /** 环境贴图是否来自兜底降级（true = PMREM 未成功，已用 CubeTexture）。 */
  get usingFallbackEnvironment(): boolean {
    return this.environmentFallback;
  }

  /** 摘除灯光与环境贴图；方向光阴影贴图随灯光释放。 */
  dispose(): void {
    for (const light of this.lights) {
      this.scene.remove(light);
      if (light instanceof THREE.DirectionalLight && light.shadow.map) {
        light.shadow.map.dispose();
        light.shadow.map = null;
      }
    }
    this.lights.length = 0;
    this.environmentTexture?.dispose();
    this.environmentTexture = null;
  }
}

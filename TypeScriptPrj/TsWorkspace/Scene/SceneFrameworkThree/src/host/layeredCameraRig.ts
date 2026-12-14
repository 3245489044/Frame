/**
 * 双相机分层装配部件（three 适配层）。
 *
 * 封装 view-camera-kit 的分层内核：主 / 视图相机父子挂载、图层掩码隔离、FOV 跟随策略、
 * 视图层灯光挂载，以及主相机位姿 → 视图相机投影的唯一同步点。
 *
 * 不创建渲染器、不碰后处理；相机对象由本部件持有，宿主经 `viewCamera` 取用。
 */
import * as THREE from 'three';
import { ViewCameraRig, type ProjectionCheck } from 'view-camera-kit';

/** 分层相机装配选项。 */
export interface LayeredCameraOptions {
  /** 主相机图层掩码（默认 0）。 */
  readonly mainLayerMask: number;
  /** 视图相机图层掩码（默认 1）。 */
  readonly viewLayerMask: number;
  /** 视图相机固定 FOV（度，fixed 策略下使用）。 */
  readonly viewFixedFov: number;
  /** 视图相机近裁剪面（米）。 */
  readonly viewNear: number;
  /** 视图相机远裁剪面（米）。 */
  readonly viewFar: number;
  /** FOV 跟随策略：followMain 联动主相机 FOV，fixed 用固定值。 */
  readonly fovPolicy: 'followMain' | 'fixed';
  /**
   * 视图相机挂载模型：
   * - `parent`（默认）：视图相机挂主相机子节点，世界变换随父相机；对局壳采用。
   * - `scene`：视图相机不挂主相机下，由宿主直接挂场景；`syncMainPose` 逐帧复制主相机位姿，
   *   规避两次 render 间父链 matrixWorld 不刷新导致视图层误剔除；面板检视采用。
   */
  readonly mount?: 'parent' | 'scene';
  /** 视图层专用 key light；不传则不挂。 */
  readonly viewLight?: {
    readonly color: THREE.ColorRepresentation;
    readonly intensity: number;
    readonly position: readonly [number, number, number];
    readonly target: readonly [number, number, number];
  };
}

export class LayeredCameraRig {
  readonly viewCamera: THREE.PerspectiveCamera;
  private readonly mount: 'parent' | 'scene';
  private readonly rig: ViewCameraRig;
  private viewLight: THREE.DirectionalLight | null = null;
  /** 上次同步给视图相机的主相机 FOV；每帧只在变化时重推投影。 */
  private cachedFov = NaN;
  /** 上次同步给视图相机的主相机宽高比。 */
  private cachedAspect = NaN;

  constructor(mainCamera: THREE.PerspectiveCamera, aspect: number, options: LayeredCameraOptions) {
    this.mount = options.mount ?? 'parent';
    this.rig = new ViewCameraRig({
      mainLayerMask: options.mainLayerMask,
      viewLayerMask: options.viewLayerMask,
      viewFixedFov: options.viewFixedFov,
      viewNear: options.viewNear,
      viewFar: options.viewFar,
      fovPolicy: options.fovPolicy,
    });
    this.viewCamera = new THREE.PerspectiveCamera(options.viewFixedFov, aspect, options.viewNear, options.viewFar);
    if (this.mount === 'parent') mainCamera.add(this.viewCamera);
    mainCamera.layers.set(options.mainLayerMask);
    this.viewCamera.layers.set(options.viewLayerMask);

    if (options.viewLight) {
      const viewKey = new THREE.DirectionalLight(options.viewLight.color, options.viewLight.intensity);
      viewKey.position.set(...options.viewLight.position);
      viewKey.target.position.set(...options.viewLight.target);
      viewKey.layers.set(options.viewLayerMask);
      viewKey.target.layers.set(options.viewLayerMask);
      this.rig.attachViewLight(viewKey);
      this.rig.attachViewLight(viewKey.target);
      this.viewCamera.add(viewKey, viewKey.target);
      this.viewLight = viewKey;
    }

    // scene 挂载模型：构造期先落一次主相机位姿 / 投影，避免首帧渲染前视图相机停在原点。
    if (this.mount === 'scene') this.syncMainPose(mainCamera);
  }

  /** 图层掩码配置。 */
  layerMasks(): { main: number; view: number } {
    return this.rig.layerMasks();
  }

  /** 窗口尺寸变化时更新宽高比，并强制下一帧重推视图投影。 */
  resize(aspect: number): void {
    this.rig.resize(aspect);
    this.cachedAspect = NaN;
  }

  /**
   * 主相机 → 视图相机唯一同步点。
   *
   * 主相机 FOV / 宽高比每帧都可能被玩家（冲刺 / ADS / 倍率）改；输入没变就跳过，
   * 避免每帧重建投影。
   *
   * @returns 本帧是否重推了视图相机投影。
   */
  syncMainPose(camera: THREE.PerspectiveCamera): boolean {
    const fov = camera.fov;
    const aspect = camera.aspect;
    if (Math.abs(fov - this.cachedFov) < 1e-3 && Math.abs(aspect - this.cachedAspect) < 1e-6) return false;
    this.cachedFov = fov;
    this.cachedAspect = aspect;
    this.rig.syncMainPose({
      x: camera.position.x,
      y: camera.position.y,
      z: camera.position.z,
      yaw: camera.rotation.y,
      pitch: camera.rotation.x,
      roll: camera.rotation.z,
      fov,
      aspect,
      near: camera.near,
      far: camera.far,
    });
    const view = this.rig.viewProjection();
    this.viewCamera.aspect = view.aspect;
    this.viewCamera.fov = view.fov;
    this.viewCamera.near = view.near;
    this.viewCamera.far = view.far;
    // scene 挂载模型：视图相机住场景而非父相机子节点，必须逐帧复制主相机位姿。
    if (this.mount === 'scene') {
      this.viewCamera.position.copy(camera.position);
      this.viewCamera.quaternion.copy(camera.quaternion);
    }
    this.viewCamera.updateProjectionMatrix();
    return true;
  }

  /** 主 / 视图相机投影一致性对照（诊断用）。 */
  checkProjection(): ProjectionCheck {
    return this.rig.checkProjection();
  }

  /** 注册视图层灯光；图层掩码由装配契约保证隔离。 */
  attachViewLight(light: { layers: { set(mask: number): void } }): void {
    this.rig.attachViewLight(light);
  }

  /** 摘除视图层灯光与视图相机，与主相机树解挂；相机对象不持 GPU 资源。 */
  dispose(): void {
    if (this.viewLight) {
      this.viewCamera.remove(this.viewLight, this.viewLight.target);
      this.viewLight = null;
    }
    this.viewCamera.parent?.remove(this.viewCamera);
  }
}

/**
 * 视口单一同步点（three 适配层）。
 *
 * 统一推导 CSS 尺寸 / 宽高比 / 像素比，再一次性落到：主相机宽高比 → 分层相机投影 →
 * 渲染器像素比 / 画布尺寸 → 后处理目标。任何容器尺寸 / 像素比 / 分辨率档位变化都走这里，
 * 避免各处各自推导导致宽高比与 RT 失配。
 *
 * 容器是唯一视口来源；窗口尺寸只在容器尚未布局（0）时兜底。
 */
import * as THREE from 'three';
import { resolveViewportSize, type ViewportSize } from 'scene-framework';
import type { LayeredCameraRig } from './layeredCameraRig.js';

/** 后处理视口写入口（结构化最小断言，PostPipeline 天然满足）。 */
export interface PostViewportSink {
  applyViewport(width: number, height: number, pixelRatio: number): void;
}

/** 视口同步依赖项。 */
export interface ViewportSyncOptions {
  readonly container: HTMLElement;
  readonly renderer: THREE.WebGLRenderer;
  readonly camera: THREE.PerspectiveCamera;
  /** 分层相机部件；未启用分层时为 null。 */
  readonly layered: LayeredCameraRig | null;
  /** 后处理管线；未启用时为 null。 */
  readonly post: PostViewportSink | null;
}

export class ViewportSync {
  constructor(private readonly options: ViewportSyncOptions) {}

  /** 解析当前视口：CSS 尺寸 → 宽高比 → 像素比。 */
  readViewport(renderScale: number, dprCap: number): ViewportSize {
    const { container } = this.options;
    return resolveViewportSize({
      containerWidth: container.clientWidth,
      containerHeight: container.clientHeight,
      windowWidth: window.innerWidth,
      windowHeight: window.innerHeight,
      devicePixelRatio: window.devicePixelRatio,
      renderScale,
      dprCap,
    });
  }

  /**
   * 一次性同步视口：相机宽高比 → 分层相机投影 → 渲染器像素比 / 画布 → 后处理 RT。
   *
   * @param renderScale 当前动态分辨率倍率（0.6–1.0）。
   * @param dprCap 档位收口的 DPR 上限。
   */
  syncViewport(renderScale: number, dprCap: number): void {
    const { width, height, aspect, pixelRatio } = this.readViewport(renderScale, dprCap);
    const { renderer, camera, layered, post } = this.options;

    camera.aspect = aspect;
    camera.updateProjectionMatrix();
    layered?.resize(aspect);
    layered?.syncMainPose(camera);

    renderer.setPixelRatio(pixelRatio);
    renderer.setSize(width, height);
    post?.applyViewport(width, height, pixelRatio);
  }
}

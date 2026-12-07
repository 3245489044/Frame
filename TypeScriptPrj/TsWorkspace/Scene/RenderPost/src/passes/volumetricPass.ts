import * as THREE from 'three';
import { VOL_FRAG } from '../shaders/index.js';
import { createFullscreenMaterial, type FullscreenDraw } from '../core/fullscreen.js';
import type { RenderTargets } from '../core/renderTargetPool.js';
import { POST_HANDLES } from '../core/postHandles.js';
import {
  requireInput,
  writeOutput,
  type FrameContext,
  type PassCapabilities,
  type RenderPass,
} from '../core/renderPass.js';
import { DepthBlurPass } from './depthBlurPass.js';

/**
 * 体积光（屏幕空间沿太阳方向步进阴影贴图）+ 双向按深度加权的可分离模糊。
 * 太阳与阴影贴图都从 ctx 取，Pass 不再持有场景对象。
 */
export class VolumetricPass implements RenderPass {
  readonly name = 'volumetric';
  readonly capabilities: PassCapabilities = { needsDepth: true, writesHdr: true };
  enabled = true;

  readonly material: THREE.ShaderMaterial;
  private readonly blur: DepthBlurPass;
  private readonly ownsBlur: boolean;

  constructor(
    private readonly draw: FullscreenDraw,
    blur?: DepthBlurPass,
  ) {
    this.material = createFullscreenMaterial(VOL_FRAG, {
      tDepth: { value: null },
      tShadow: { value: null },
      uInvProj: { value: new THREE.Matrix4() },
      uInvView: { value: new THREE.Matrix4() },
      uShadowMatrix: { value: new THREE.Matrix4() },
      uCamPos: { value: new THREE.Vector3() },
      uSunDir: { value: new THREE.Vector3(0, 1, 0) },
      uSunColor: { value: new THREE.Color(0xffb070) },
      uAmbient: { value: new THREE.Color(0x223038) },
      uHor: { value: new THREE.Color(0.95, 0.55, 0.28) },
      uHorAway: { value: new THREE.Color(0.16, 0.22, 0.3) },
      uRes: { value: new THREE.Vector2(1, 1) },
      uNear: { value: 0.08 },
      uFar: { value: 420 },
      uSigma: { value: 0.0034 },
      uMaxDist: { value: 170 },
      uStrength: { value: 1.0 },
      uHasShadow: { value: 0 },
      uFarZ: { value: 900 },
      uFarHaze: { value: 0.42 },
    });
    this.blur = blur ?? new DepthBlurPass(draw);
    this.ownsBlur = blur === undefined;
  }

  /** 从 ctx 取相机/太阳/场景深度，产出 `volumetric` 句柄；无阴影贴图时本帧不产出。 */
  execute(ctx: FrameContext): void {
    if (!this.enabled) return;
    const shadowMap = ctx.sun.shadow.map;
    if (!shadowMap) return;
    const depth = requireInput(ctx, POST_HANDLES.sceneDepth);
    const vol = this.shade(ctx.camera, ctx.sun, depth, shadowMap, ctx.targets);
    writeOutput(ctx, POST_HANDLES.volumetric, vol);
  }

  /** @deprecated 走 execute(ctx)；此签名保留给旧接线。 */
  render(
    camera: THREE.PerspectiveCamera,
    sun: THREE.DirectionalLight,
    depth: THREE.Texture | null,
    shadowMap: THREE.WebGLRenderTarget,
    targets: RenderTargets,
    blur: DepthBlurPass,
  ): THREE.Texture {
    return this.shade(camera, sun, depth, shadowMap, targets, blur);
  }

  /** 无自有资源可重建；体积光尺寸跟随目标池。 */
  resize(): void {
    // 目标池重建即完成。
  }

  dispose(): void {
    this.material.dispose();
    if (this.ownsBlur) this.blur.dispose();
  }

  private shade(
    camera: THREE.PerspectiveCamera,
    sun: THREE.DirectionalLight,
    depth: THREE.Texture | null,
    shadowMap: THREE.WebGLRenderTarget,
    targets: RenderTargets,
    blur: DepthBlurPass = this.blur,
  ): THREE.Texture {
    const vol = this.material.uniforms;
    vol.tDepth.value = depth;
    (vol.uInvProj.value as THREE.Matrix4).copy(camera.projectionMatrixInverse);
    (vol.uInvView.value as THREE.Matrix4).copy(camera.matrixWorld);
    (vol.uShadowMatrix.value as THREE.Matrix4).copy(sun.shadow.matrix);
    (vol.uCamPos.value as THREE.Vector3).setFromMatrixPosition(camera.matrixWorld);
    (vol.uSunDir.value as THREE.Vector3).copy(sun.position).normalize();
    // 参考数值：volSunScale .85 / volSigma .0034 / volMaxDist 170 / volAmbient .2
    (vol.uSunColor.value as THREE.Color).copy(sun.color).multiplyScalar(sun.intensity * 0.85);
    (vol.uAmbient.value as THREE.Color).setRGB(0.42 * 0.2, 0.47 * 0.2, 0.52 * 0.2);
    vol.uHasShadow.value = 1;
    vol.tShadow.value = shadowMap.texture;
    (vol.uRes.value as THREE.Vector2).set(targets.vol.width, targets.vol.height);
    vol.uNear.value = camera.near;
    vol.uFar.value = camera.far;
    vol.uSigma.value = 0.0034;
    vol.uMaxDist.value = 170;
    vol.uStrength.value = 0.85;
    vol.uFarZ.value = camera.far;
    vol.uFarHaze.value = 0.42;
    this.draw(this.material, targets.volTmp);

    blur.render(
      targets.volTmp.texture,
      targets.vol,
      depth,
      1 / targets.volTmp.width,
      0,
      0.3,
    );
    blur.render(
      targets.vol.texture,
      targets.volTmp,
      depth,
      0,
      1 / targets.volTmp.height,
      0.3,
    );
    return targets.volTmp.texture;
  }
}

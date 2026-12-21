import * as THREE from 'three';
import { SSAO_FRAG } from '../shaders/index.js';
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
import type { SsaoPolicy } from '../core/renderTargetPolicy.js';

/**
 * SSAO：屏空间环境光遮蔽 + 双向按深度加权的可分离模糊。
 *
 * 模糊核是「子步骤」不是独立流水级 —— 同一材质在 AO 与体积光里各被调用两次、
 * 目标不同，因此以构造函数注入（默认自建，仅自建时由本 Pass 负责释放）。
 */
export class SsaoPass implements RenderPass {
  readonly name = 'ssao';
  readonly capabilities: PassCapabilities = { needsDepth: true };
  enabled = true;

  readonly material: THREE.ShaderMaterial;
  private readonly blur: DepthBlurPass;
  private readonly ownsBlur: boolean;

  constructor(
    private readonly draw: FullscreenDraw,
    blur?: DepthBlurPass,
  ) {
    this.material = createFullscreenMaterial(SSAO_FRAG, {
      tDepth: { value: null },
      uInvProj: { value: new THREE.Matrix4() },
      uProj: { value: new THREE.Matrix4() },
      uRes: { value: new THREE.Vector2(1, 1) },
      uNear: { value: 0.08 },
      uFar: { value: 420 },
      uRadius: { value: 0.9 },
      uIntensity: { value: 1.6 },
    });
    this.blur = blur ?? new DepthBlurPass(draw);
    this.ownsBlur = blur === undefined;
  }

  updateProjection(camera: THREE.PerspectiveCamera): void {
    const uniforms = this.material.uniforms;
    (uniforms.uInvProj.value as THREE.Matrix4).copy(camera.projectionMatrixInverse);
    (uniforms.uProj.value as THREE.Matrix4).copy(camera.projectionMatrix);
  }

  /** 按画质档收敛半径/强度；未设置前保留构造默认值。 */
  applyPolicy(policy: SsaoPolicy): void {
    const uniforms = this.material.uniforms;
    uniforms.uRadius.value = policy.radius;
    uniforms.uIntensity.value = policy.intensity;
  }

  /** 从 ctx 取场景深度与相机，产出 `ao` 句柄。 */
  execute(ctx: FrameContext): void {
    if (!this.enabled) return;
    const depth = requireInput(ctx, POST_HANDLES.sceneDepth);
    const ao = this.shade(ctx.camera, depth, ctx.targets);
    writeOutput(ctx, POST_HANDLES.ao, ao);
  }

  /** @deprecated 走 execute(ctx)；此签名保留给旧接线。 */
  render(
    camera: THREE.PerspectiveCamera,
    depth: THREE.Texture | null,
    targets: RenderTargets,
    blur: DepthBlurPass,
  ): THREE.Texture {
    return this.shade(camera, depth, targets, blur);
  }

  /** 无自有资源可重建；AO 尺寸跟随目标池。 */
  resize(): void {
    // 目标池重建即完成；这里没有需要单独重建的贴图/程序。
  }

  dispose(): void {
    this.material.dispose();
    if (this.ownsBlur) this.blur.dispose();
  }

  private shade(
    camera: THREE.PerspectiveCamera,
    depth: THREE.Texture | null,
    targets: RenderTargets,
    blur: DepthBlurPass = this.blur,
  ): THREE.Texture {
    this.updateProjection(camera);
    const uniforms = this.material.uniforms;
    // 帧图保证本 pass 活动时 ao/aoTmp 已按需分配。
    const aoTarget = targets.ao!;
    const aoTmp = targets.aoTmp!;
    uniforms.tDepth.value = depth;
    (uniforms.uRes.value as THREE.Vector2).set(aoTarget.width, aoTarget.height);
    uniforms.uNear.value = camera.near;
    uniforms.uFar.value = camera.far;
    this.draw(this.material, aoTmp);

    blur.render(
      aoTmp.texture,
      aoTarget,
      depth,
      1 / aoTmp.width,
      0,
      0.04,
      camera.near,
      camera.far,
    );
    blur.render(
      aoTarget.texture,
      aoTmp,
      depth,
      0,
      1 / aoTmp.height,
      0.04,
    );
    return aoTmp.texture;
  }
}

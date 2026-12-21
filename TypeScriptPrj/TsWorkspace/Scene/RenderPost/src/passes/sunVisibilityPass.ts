import * as THREE from 'three';
import { SUNVIS_FRAG } from '../shaders/index.js';
import { createFullscreenMaterial, type FullscreenDraw } from '../core/fullscreen.js';
import { POST_HANDLES } from '../core/postHandles.js';
import {
  writeOutput,
  type FrameContext,
  type PassCapabilities,
  type RenderPass,
} from '../core/renderPass.js';

/**
 * 太阳可见度通道（16×9）：沿太阳方向在阴影贴图里步进，得到「太阳被遮了多少」。
 *
 * 上一版这段是管线内的匿名材质 + 裸 pass 调用；收编成独立 Pass 后，
 * 太阳相机位置/方向只写进自己的 uniform，不再借用管线的临时向量。
 */
export class SunVisibilityPass implements RenderPass {
  readonly name = 'sun-visibility';
  readonly capabilities: PassCapabilities = { writesHdr: true };
  enabled = true;

  readonly material: THREE.ShaderMaterial;

  constructor(private readonly draw: FullscreenDraw) {
    this.material = createFullscreenMaterial(SUNVIS_FRAG, {
      tShadow: { value: null },
      uShadowMatrix: { value: new THREE.Matrix4() },
      uCamPos: { value: new THREE.Vector3() },
      uSunDir: { value: new THREE.Vector3(0, 1, 0) },
      uHasShadow: { value: 0 },
    });
  }

  execute(ctx: FrameContext): void {
    if (!this.enabled) return;
    const sun = ctx.sun;
    const shadowMap = sun.shadow.map;
    const uniforms = this.material.uniforms;
    uniforms.tShadow.value = shadowMap ? shadowMap.texture : null;
    (uniforms.uShadowMatrix.value as THREE.Matrix4).copy(sun.shadow.matrix);
    (uniforms.uCamPos.value as THREE.Vector3).setFromMatrixPosition(ctx.camera.matrixWorld);
    (uniforms.uSunDir.value as THREE.Vector3).copy(sun.position).normalize();
    uniforms.uHasShadow.value = shadowMap ? 1 : 0;
    const target = ctx.targets.sunVis!;
    this.draw(this.material, target);
    writeOutput(ctx, POST_HANDLES.sunVisibility, target.texture);
  }

  /** 无自有资源可重建；16×9 目标由目标池统一重建。 */
  resize(): void {
    // 目标池重建即完成。
  }

  dispose(): void {
    this.material.dispose();
  }
}

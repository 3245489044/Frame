import * as THREE from 'three';
import { FINAL_FRAG } from '../shaders/index.js';
import { createFullscreenMaterial, type FullscreenDraw } from '../core/fullscreen.js';
import { POST_HANDLES } from '../core/postHandles.js';
import {
  requireInput,
  type FrameContext,
  type RenderPass,
} from '../core/renderPass.js';

/** 终合成：FXAA + 锐化 + 颗粒，直接写画布（target = null）。 */
export class FinalPass implements RenderPass {
  readonly name = 'final';
  enabled = true;

  readonly material: THREE.ShaderMaterial;

  constructor(private readonly draw: FullscreenDraw) {
    this.material = createFullscreenMaterial(FINAL_FRAG, {
      tSrc: { value: null },
      uTexel: { value: new THREE.Vector2() },
      uTime: { value: 0 },
      uGrain: { value: 0.02 },
      uSharpen: { value: 0.30 },
    });
  }

  execute(ctx: FrameContext): void {
    if (!this.enabled) return;
    const source = requireInput(ctx, POST_HANDLES.ldr);
    this.shade(source, ctx.width, ctx.height, ctx.time);
  }

  /** @deprecated 走 execute(ctx)；此签名保留给旧接线。 */
  render(source: THREE.Texture, width: number, height: number, time: number): void {
    this.shade(source, width, height, time);
  }

  /** 无自有资源可重建。 */
  resize(): void {
    // 逐像素参数从 ctx 的宽高算，不需要额外重建。
  }

  dispose(): void {
    this.material.dispose();
  }

  private shade(source: THREE.Texture, width: number, height: number, time: number): void {
    const uniforms = this.material.uniforms;
    uniforms.tSrc.value = source;
    (uniforms.uTexel.value as THREE.Vector2).set(1 / width, 1 / height);
    uniforms.uTime.value = time;
    this.draw(this.material, null);
  }
}

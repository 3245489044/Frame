import * as THREE from 'three';
import { ADAPT_FRAG } from '../shaders/index.js';
import { createFullscreenMaterial, type FullscreenDraw } from '../core/fullscreen.js';
import { POST_HANDLES } from '../core/postHandles.js';
import {
  requireInput,
  writeOutput,
  type FrameContext,
  type RenderPass,
} from '../core/renderPass.js';

/** 曝光收敛时间常数（秒）：约 1.5s 从上一帧亮度收敛到本帧。 */
const TAU = 1.5;

/**
 * 自适应曝光：从 Bloom 最深 mip 读平均亮度，按 tau 收敛到 1×1 目标。
 *
 * 双缓冲的乒乓下标归本 Pass 所有（不再散在管线里），尺寸变化时由 resize 归零。
 * 调色采样的是**上一帧**结果，所以输出句柄 `adaptation` 指向读缓冲而非写缓冲。
 */
export class ExposurePass implements RenderPass {
  readonly name = 'exposure';
  enabled = true;

  readonly material: THREE.ShaderMaterial;
  private index = 0;

  constructor(private readonly draw: FullscreenDraw) {
    this.material = createFullscreenMaterial(ADAPT_FRAG, {
      tPrev: { value: null },
      tLum: { value: null },
      tSunVis: { value: null },
      uRate: { value: 0.02 },
    });
  }

  execute(ctx: FrameContext): void {
    if (!this.enabled) return;
    const luminance = requireInput(ctx, POST_HANDLES.luminance);
    const sunVisibility = requireInput(ctx, POST_HANDLES.sunVisibility);
    const targets = ctx.targets;
    const previous = this.index === 0 ? targets.adaptA! : targets.adaptB!;
    const next = this.index === 0 ? targets.adaptB! : targets.adaptA!;

    this.shade(ctx.dt, previous, next, luminance, sunVisibility);
    writeOutput(ctx, POST_HANDLES.adaptation, previous.texture);
    this.index = 1 - this.index;
  }

  /** @deprecated 走 execute(ctx)；此签名保留给旧接线（乒乓下标由管线自管）。 */
  render(
    dt: number,
    previous: THREE.WebGLRenderTarget,
    next: THREE.WebGLRenderTarget,
    luminance: THREE.Texture,
    sunVisibility: THREE.Texture,
  ): void {
    this.shade(dt, previous, next, luminance, sunVisibility);
  }

  /** 尺寸变化会换掉双缓冲目标，历史曝光不再有效，下标归零重新起算。 */
  resize(): void {
    this.index = 0;
  }

  dispose(): void {
    this.material.dispose();
  }

  private shade(
    dt: number,
    previous: THREE.WebGLRenderTarget,
    next: THREE.WebGLRenderTarget,
    luminance: THREE.Texture,
    sunVisibility: THREE.Texture,
  ): void {
    const uniforms = this.material.uniforms;
    uniforms.tPrev.value = previous.texture;
    uniforms.tLum.value = luminance;
    uniforms.tSunVis.value = sunVisibility;
    uniforms.uRate.value = 1 - Math.exp(-Math.max(dt, 0) / TAU);
    this.draw(this.material, next);
  }
}

import * as THREE from 'three';
import { COMPOSITE_FRAG } from '../shaders/index.js';
import { createFullscreenMaterial, type FullscreenDraw } from '../core/fullscreen.js';
import { POST_HANDLES } from '../core/postHandles.js';
import {
  optionalInput,
  requireInput,
  writeOutput,
  type FrameContext,
  type RenderPass,
} from '../core/renderPass.js';

/**
 * 合成：场景色 × AO × 体积光。
 *
 * 开关不再由管线传布尔：本帧没产出 `ao` / `volumetric` 句柄即视为该通道关闭
 * （与旧 `useAo/useVol` 完全等价，因为两者只在产出时才传纹理）。
 */
export class CompositePass implements RenderPass {
  readonly name = 'composite';
  enabled = true;

  readonly material: THREE.ShaderMaterial;

  constructor(private readonly draw: FullscreenDraw) {
    this.material = createFullscreenMaterial(COMPOSITE_FRAG, {
      tColor: { value: null },
      tAO: { value: null },
      tVol: { value: null },
      uAoOn: { value: 1 },
      uVolOn: { value: 1 },
      uAoStrength: { value: 0.95 },
    });
  }

  execute(ctx: FrameContext): void {
    if (!this.enabled) return;
    const color = requireInput(ctx, POST_HANDLES.sceneColor);
    const ao = optionalInput(ctx, POST_HANDLES.ao);
    const vol = optionalInput(ctx, POST_HANDLES.volumetric);
    const target = ctx.targets.composite!;
    this.shade(color, ao, ao !== null, vol, vol !== null, target);
    writeOutput(ctx, POST_HANDLES.composite, target.texture);
  }

  /** @deprecated 走 execute(ctx)；此签名保留给旧接线。 */
  render(
    color: THREE.Texture,
    ao: THREE.Texture | null,
    aoOn: boolean,
    vol: THREE.Texture | null,
    volOn: boolean,
    target: THREE.WebGLRenderTarget,
  ): void {
    this.shade(color, ao, aoOn, vol, volOn, target);
  }

  resize(): void {
    // 输出目标由目标池统一重建。
  }

  dispose(): void {
    this.material.dispose();
  }

  private shade(
    color: THREE.Texture,
    ao: THREE.Texture | null,
    aoOn: boolean,
    vol: THREE.Texture | null,
    volOn: boolean,
    target: THREE.WebGLRenderTarget,
  ): void {
    const uniforms = this.material.uniforms;
    uniforms.tColor.value = color;
    if (ao) uniforms.tAO.value = ao;
    uniforms.uAoOn.value = aoOn ? 1 : 0;
    if (vol) uniforms.tVol.value = vol;
    uniforms.uVolOn.value = volOn ? 1 : 0;
    this.draw(this.material, target);
  }
}

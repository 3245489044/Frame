import * as THREE from 'three';
import { DOWN_FRAG, STREAK_FRAG, UP_FRAG } from '../shaders/index.js';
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

export interface BloomResult {
  bloom: THREE.Texture;
  streak: THREE.Texture;
  luminance: THREE.Texture;
  strength: number;
  streakStrength: number;
}

/** Bloom 关闭时强度归零，调色阶段据此跳过采样。 */
const BLOOM_STRENGTH = 0.065;
const STREAK_STRENGTH = 0.03;

/**
 * Bloom（6 级降采样 + 上采样叠加）与拉丝（两次大范围横向模糊）。
 *
 * 与其它 Pass 的差别：关闭时**仍然要写回退句柄**（bloom/streak 指回合成结果、
 * 强度为 0），所以 `enabled=false` 由本 Pass 内部短路，而不是让管线跳过 dispatch。
 */
export class BloomPass implements RenderPass {
  readonly name = 'bloom';
  readonly capabilities: PassCapabilities = { writesHdr: true };
  enabled = true;

  readonly downMaterial: THREE.ShaderMaterial;
  readonly upMaterial: THREE.ShaderMaterial;
  readonly streakMaterial: THREE.ShaderMaterial;

  /** 最近一次 execute 产出的强度标量（供调色阶段读取）。 */
  strength = 0;
  streakStrength = 0;

  constructor(private readonly draw: FullscreenDraw) {
    this.downMaterial = createFullscreenMaterial(DOWN_FRAG, {
      tSrc: { value: null },
      uTexel: { value: new THREE.Vector2() },
      uFirst: { value: 0 },
    });
    this.upMaterial = createFullscreenMaterial(UP_FRAG, {
      tLow: { value: null },
      tHigh: { value: null },
      uTexel: { value: new THREE.Vector2() },
      uMix: { value: 0.62 },
    });
    this.streakMaterial = createFullscreenMaterial(STREAK_FRAG, {
      tSrc: { value: null },
      uTexel: { value: new THREE.Vector2() },
      uThreshold: { value: 2.2 },
    });
  }

  execute(ctx: FrameContext): void {
    const source = requireInput(ctx, POST_HANDLES.composite);
    const result = this.shade(this.enabled, ctx.targets, source);
    writeOutput(ctx, POST_HANDLES.bloom, result.bloom);
    writeOutput(ctx, POST_HANDLES.streak, result.streak);
    writeOutput(ctx, POST_HANDLES.luminance, result.luminance);
    this.strength = result.strength;
    this.streakStrength = result.streakStrength;
  }

  /** @deprecated 走 execute(ctx)；此签名保留给旧接线。 */
  render(
    enabled: boolean,
    targets: RenderTargets,
    composite: THREE.WebGLRenderTarget,
  ): BloomResult {
    return this.shade(enabled, targets, composite.texture);
  }

  /** 无自有资源可重建；各层目标由目标池统一重建。 */
  resize(): void {
    // 目标池重建即完成。
  }

  dispose(): void {
    this.downMaterial.dispose();
    this.upMaterial.dispose();
    this.streakMaterial.dispose();
  }

  private shade(
    enabled: boolean,
    targets: RenderTargets,
    compositeTexture: THREE.Texture,
  ): BloomResult {
    if (!enabled) {
      return {
        bloom: compositeTexture,
        streak: compositeTexture,
        luminance: compositeTexture,
        strength: 0,
        streakStrength: 0,
      };
    }

    const rtDown = targets.down!;
    const rtUp = targets.up!;
    const streakA = targets.streakA!;
    const streakB = targets.streakB!;
    let src: THREE.Texture = compositeTexture;
    for (let i = 0; i < rtDown.length; i++) {
      this.downMaterial.uniforms.tSrc.value = src;
      (this.downMaterial.uniforms.uTexel.value as THREE.Vector2)
        .set(1 / rtDown[i].width, 1 / rtDown[i].height);
      this.downMaterial.uniforms.uFirst.value = i === 0 ? 1 : 0;
      this.draw(this.downMaterial, rtDown[i]);
      src = rtDown[i].texture;
    }

    // up 链按绘制顺序（小→大）遍历：第 i 步读上一步结果与同尺寸的 down 层。
    // rtUp[i] 与 rtDown[rtUp.length - 1 - i] 同尺寸，最终 bloom = rtUp[last]。
    let low: THREE.WebGLRenderTarget = rtDown[rtDown.length - 1];
    for (let i = 0; i < rtUp.length; i++) {
      const high = rtDown[rtUp.length - 1 - i];
      this.upMaterial.uniforms.tLow.value = low.texture;
      this.upMaterial.uniforms.tHigh.value = high.texture;
      (this.upMaterial.uniforms.uTexel.value as THREE.Vector2).set(1 / low.width, 1 / low.height);
      this.upMaterial.uniforms.uMix.value = 0.62;
      this.draw(this.upMaterial, rtUp[i]);
      low = rtUp[i];
    }

    // Streak
    const sw = streakA.width;
    this.streakMaterial.uniforms.tSrc.value = rtDown[2].texture;
    (this.streakMaterial.uniforms.uTexel.value as THREE.Vector2).set(1.5 / sw, 0);
    this.streakMaterial.uniforms.uThreshold.value = 2.2;
    this.draw(this.streakMaterial, streakA);
    this.streakMaterial.uniforms.tSrc.value = streakA.texture;
    (this.streakMaterial.uniforms.uTexel.value as THREE.Vector2).set(5 / sw, 0);
    this.streakMaterial.uniforms.uThreshold.value = 0;
    this.draw(this.streakMaterial, streakB);

    return {
      bloom: rtUp[rtUp.length - 1].texture,
      streak: streakB.texture,
      luminance: rtDown[rtDown.length - 1].texture,
      strength: BLOOM_STRENGTH,
      streakStrength: STREAK_STRENGTH,
    };
  }
}

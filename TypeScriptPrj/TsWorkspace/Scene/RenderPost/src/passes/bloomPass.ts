import * as THREE from 'three';
import { DOWN_FRAG, STREAK_FRAG, UP_FRAG } from '../shaders/index.js';
import { createFullscreenMaterial, type FullscreenDraw } from '../core/fullscreen.js';
import type { RenderTargets } from '../core/renderTargetPool.js';

export interface BloomResult {
  bloom: THREE.Texture;
  streak: THREE.Texture;
  luminance: THREE.Texture;
  strength: number;
  streakStrength: number;
}

export class BloomPass {
  readonly downMaterial: THREE.ShaderMaterial;
  readonly upMaterial: THREE.ShaderMaterial;
  readonly streakMaterial: THREE.ShaderMaterial;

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

  render(enabled: boolean, targets: RenderTargets, composite: THREE.WebGLRenderTarget): BloomResult {
    if (!enabled) {
      return {
        bloom: composite.texture,
        streak: composite.texture,
        luminance: composite.texture,
        strength: 0,
        streakStrength: 0,
      };
    }

    const rtDown = targets.down;
    const rtUp = targets.up;
    let src: THREE.Texture = composite.texture;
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
    const sw = targets.streakA.width;
    this.streakMaterial.uniforms.tSrc.value = rtDown[2].texture;
    (this.streakMaterial.uniforms.uTexel.value as THREE.Vector2).set(1.5 / sw, 0);
    this.streakMaterial.uniforms.uThreshold.value = 2.2;
    this.draw(this.streakMaterial, targets.streakA);
    this.streakMaterial.uniforms.tSrc.value = targets.streakA.texture;
    (this.streakMaterial.uniforms.uTexel.value as THREE.Vector2).set(5 / sw, 0);
    this.streakMaterial.uniforms.uThreshold.value = 0;
    this.draw(this.streakMaterial, targets.streakB);

    return {
      bloom: rtUp[rtUp.length - 1].texture,
      streak: targets.streakB.texture,
      luminance: rtDown[rtDown.length - 1].texture,
      strength: 0.065,
      streakStrength: 0.03,
    };
  }

  dispose(): void {
    this.downMaterial.dispose();
    this.upMaterial.dispose();
    this.streakMaterial.dispose();
  }
}

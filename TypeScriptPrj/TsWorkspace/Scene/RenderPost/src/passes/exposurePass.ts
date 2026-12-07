import * as THREE from 'three';
import { ADAPT_FRAG } from '../shaders/index.js';
import { createFullscreenMaterial, type FullscreenDraw } from '../core/fullscreen.js';

export class ExposurePass {
  readonly material: THREE.ShaderMaterial;

  constructor(private readonly draw: FullscreenDraw) {
    this.material = createFullscreenMaterial(ADAPT_FRAG, {
      tPrev: { value: null },
      tLum: { value: null },
      tSunVis: { value: null },
      uRate: { value: 0.02 },
    });
  }

  render(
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
    uniforms.uRate.value = 1 - Math.exp(-Math.max(dt, 0) / 1.5);
    this.draw(this.material, next);
  }

  dispose(): void {
    this.material.dispose();
  }
}

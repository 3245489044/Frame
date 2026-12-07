import * as THREE from 'three';
import { COMPOSITE_FRAG } from '../shaders/index.js';
import { createFullscreenMaterial, type FullscreenDraw } from '../core/fullscreen.js';

export class CompositePass {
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

  render(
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

  dispose(): void {
    this.material.dispose();
  }
}

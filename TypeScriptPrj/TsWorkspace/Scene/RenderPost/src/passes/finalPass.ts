import * as THREE from 'three';
import { FINAL_FRAG } from '../shaders/index.js';
import { createFullscreenMaterial, type FullscreenDraw } from '../core/fullscreen.js';

export class FinalPass {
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

  render(source: THREE.Texture, width: number, height: number, time: number): void {
    const uniforms = this.material.uniforms;
    uniforms.tSrc.value = source;
    (uniforms.uTexel.value as THREE.Vector2).set(1 / width, 1 / height);
    uniforms.uTime.value = time;
    this.draw(this.material, null);
  }

  dispose(): void {
    this.material.dispose();
  }
}

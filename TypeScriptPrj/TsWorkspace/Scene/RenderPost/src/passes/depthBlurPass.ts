import * as THREE from 'three';
import { BLUR_FRAG } from '../shaders/index.js';
import { createFullscreenMaterial, type FullscreenDraw } from '../core/fullscreen.js';

export class DepthBlurPass {
  readonly material: THREE.ShaderMaterial;

  constructor(private readonly draw: FullscreenDraw) {
    this.material = createFullscreenMaterial(BLUR_FRAG, {
      tSrc: { value: null },
      tDepth: { value: null },
      uTexel: { value: new THREE.Vector2() },
      uNear: { value: 0.08 },
      uFar: { value: 420 },
      uTol: { value: 0.04 },
    });
  }

  render(
    source: THREE.Texture,
    target: THREE.WebGLRenderTarget,
    depth: THREE.Texture | null,
    texelX: number,
    texelY: number,
    tolerance: number,
    near?: number,
    far?: number,
  ): void {
    const uniforms = this.material.uniforms;
    uniforms.tDepth.value = depth;
    if (near !== undefined) uniforms.uNear.value = near;
    if (far !== undefined) uniforms.uFar.value = far;
    uniforms.uTol.value = tolerance;
    uniforms.tSrc.value = source;
    (uniforms.uTexel.value as THREE.Vector2).set(texelX, texelY);
    this.draw(this.material, target);
  }

  dispose(): void {
    this.material.dispose();
  }
}

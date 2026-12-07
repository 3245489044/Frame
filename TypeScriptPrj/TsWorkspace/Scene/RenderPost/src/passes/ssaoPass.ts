import * as THREE from 'three';
import { SSAO_FRAG } from '../shaders/index.js';
import { createFullscreenMaterial, type FullscreenDraw } from '../core/fullscreen.js';
import type { RenderTargets } from '../core/renderTargetPool.js';
import type { DepthBlurPass } from './depthBlurPass.js';

export class SsaoPass {
  readonly material: THREE.ShaderMaterial;

  constructor(private readonly draw: FullscreenDraw) {
    this.material = createFullscreenMaterial(SSAO_FRAG, {
      tDepth: { value: null },
      uInvProj: { value: new THREE.Matrix4() },
      uProj: { value: new THREE.Matrix4() },
      uRes: { value: new THREE.Vector2(1, 1) },
      uNear: { value: 0.08 },
      uFar: { value: 420 },
      uRadius: { value: 0.9 },
      uIntensity: { value: 1.6 },
    });
  }

  updateProjection(camera: THREE.PerspectiveCamera): void {
    const uniforms = this.material.uniforms;
    (uniforms.uInvProj.value as THREE.Matrix4).copy(camera.projectionMatrixInverse);
    (uniforms.uProj.value as THREE.Matrix4).copy(camera.projectionMatrix);
  }

  render(
    camera: THREE.PerspectiveCamera,
    depth: THREE.Texture | null,
    targets: RenderTargets,
    blur: DepthBlurPass,
  ): THREE.Texture {
    const uniforms = this.material.uniforms;
    uniforms.tDepth.value = depth;
    (uniforms.uRes.value as THREE.Vector2).set(targets.ao.width, targets.ao.height);
    uniforms.uNear.value = camera.near;
    uniforms.uFar.value = camera.far;
    this.draw(this.material, targets.aoTmp);

    blur.render(
      targets.aoTmp.texture,
      targets.ao,
      depth,
      1 / targets.aoTmp.width,
      0,
      0.04,
      camera.near,
      camera.far,
    );
    blur.render(
      targets.ao.texture,
      targets.aoTmp,
      depth,
      0,
      1 / targets.aoTmp.height,
      0.04,
    );
    return targets.aoTmp.texture;
  }

  dispose(): void {
    this.material.dispose();
  }
}

import * as THREE from 'three';
import { VOL_FRAG } from '../shaders/index.js';
import { createFullscreenMaterial, type FullscreenDraw } from '../core/fullscreen.js';
import type { RenderTargets } from '../core/renderTargetPool.js';
import type { DepthBlurPass } from './depthBlurPass.js';

export class VolumetricPass {
  readonly material: THREE.ShaderMaterial;

  constructor(private readonly draw: FullscreenDraw) {
    this.material = createFullscreenMaterial(VOL_FRAG, {
      tDepth: { value: null },
      tShadow: { value: null },
      uInvProj: { value: new THREE.Matrix4() },
      uInvView: { value: new THREE.Matrix4() },
      uShadowMatrix: { value: new THREE.Matrix4() },
      uCamPos: { value: new THREE.Vector3() },
      uSunDir: { value: new THREE.Vector3(0, 1, 0) },
      uSunColor: { value: new THREE.Color(0xffb070) },
      uAmbient: { value: new THREE.Color(0x223038) },
      uHor: { value: new THREE.Color(0.95, 0.55, 0.28) },
      uHorAway: { value: new THREE.Color(0.16, 0.22, 0.3) },
      uRes: { value: new THREE.Vector2(1, 1) },
      uNear: { value: 0.08 },
      uFar: { value: 420 },
      uSigma: { value: 0.0034 },
      uMaxDist: { value: 170 },
      uStrength: { value: 1.0 },
      uHasShadow: { value: 0 },
      uFarZ: { value: 900 },
      uFarHaze: { value: 0.42 },
    });
  }

  render(
    camera: THREE.PerspectiveCamera,
    sun: THREE.DirectionalLight,
    depth: THREE.Texture | null,
    shadowMap: THREE.WebGLRenderTarget,
    targets: RenderTargets,
    blur: DepthBlurPass,
  ): THREE.Texture {
    const vol = this.material.uniforms;
    vol.tDepth.value = depth;
    (vol.uInvProj.value as THREE.Matrix4).copy(camera.projectionMatrixInverse);
    (vol.uInvView.value as THREE.Matrix4).copy(camera.matrixWorld);
    (vol.uShadowMatrix.value as THREE.Matrix4).copy(sun.shadow.matrix);
    (vol.uCamPos.value as THREE.Vector3).setFromMatrixPosition(camera.matrixWorld);
    (vol.uSunDir.value as THREE.Vector3).copy(sun.position).normalize();
    // 参考数值：volSunScale .85 / volSigma .0034 / volMaxDist 170 / volAmbient .2
    (vol.uSunColor.value as THREE.Color).copy(sun.color).multiplyScalar(sun.intensity * 0.85);
    (vol.uAmbient.value as THREE.Color).setRGB(0.42 * 0.2, 0.47 * 0.2, 0.52 * 0.2);
    vol.uHasShadow.value = 1;
    vol.tShadow.value = shadowMap.texture;
    (vol.uRes.value as THREE.Vector2).set(targets.vol.width, targets.vol.height);
    vol.uNear.value = camera.near;
    vol.uFar.value = camera.far;
    vol.uSigma.value = 0.0034;
    vol.uMaxDist.value = 170;
    vol.uStrength.value = 0.85;
    vol.uFarZ.value = camera.far;
    vol.uFarHaze.value = 0.42;
    this.draw(this.material, targets.volTmp);

    blur.render(
      targets.volTmp.texture,
      targets.vol,
      depth,
      1 / targets.volTmp.width,
      0,
      0.3,
    );
    blur.render(
      targets.vol.texture,
      targets.volTmp,
      depth,
      0,
      1 / targets.volTmp.height,
      0.3,
    );
    return targets.volTmp.texture;
  }

  dispose(): void {
    this.material.dispose();
  }
}

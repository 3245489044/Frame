import * as THREE from 'three';
import { QUAD_VERT } from '../shaders/index.js';

export type FullscreenDraw = (
  material: THREE.ShaderMaterial,
  target: THREE.WebGLRenderTarget | null,
) => void;

export function createFullscreenMaterial(
  fragmentShader: string,
  uniforms: Record<string, THREE.IUniform>,
): THREE.ShaderMaterial {
  return new THREE.ShaderMaterial({
    vertexShader: QUAD_VERT,
    fragmentShader,
    uniforms,
    depthTest: false,
    depthWrite: false,
    toneMapped: false,
  });
}

import * as THREE from 'three';
import { BLUR_FRAG } from '../shaders/index.js';
import { createFullscreenMaterial, type FullscreenDraw } from '../core/fullscreen.js';

/**
 * 按深度加权的可分离模糊核（单方向一次绘制）。
 *
 * 定位：这是 Pass 的**子步骤**，不是独立流水级 —— SSAO 与体积光各自连续调用两次
 * （横向 + 纵向、目标不同、容差不同），因此不在管线注册表内，也不实现 RenderPass 的
 * 单槽 execute。所有权由创建者承担：管线自建一份共享给 AO/体积光，两者不各自释放。
 */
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

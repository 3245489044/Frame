import * as THREE from 'three';
import type { Quality } from '../quality.js';
import {
  computeRenderTargetSizes,
  msaaSamples,
} from './renderTargetPolicy.js';

export interface RenderTargets {
  scene: THREE.WebGLRenderTarget;
  composite: THREE.WebGLRenderTarget;
  ldr: THREE.WebGLRenderTarget;
  aoTmp: THREE.WebGLRenderTarget;
  ao: THREE.WebGLRenderTarget;
  volTmp: THREE.WebGLRenderTarget;
  vol: THREE.WebGLRenderTarget;
  down: THREE.WebGLRenderTarget[];
  up: THREE.WebGLRenderTarget[];
  streakA: THREE.WebGLRenderTarget;
  streakB: THREE.WebGLRenderTarget;
  reflect: THREE.WebGLRenderTarget;
  sunVis: THREE.WebGLRenderTarget;
  adaptA: THREE.WebGLRenderTarget;
  adaptB: THREE.WebGLRenderTarget;
}

/** Owns post-processing render-target allocation, recreation and disposal. */
export class RenderTargetPool {
  private targets?: RenderTargets;

  constructor(
    private readonly hdr: boolean,
    private readonly webgl2: boolean,
  ) {}

  get current(): RenderTargets | undefined {
    return this.targets;
  }

  rebuild(width: number, height: number, quality: Quality): RenderTargets {
    this.dispose();
    const sizes = computeRenderTargetSizes(width, height, quality);

    // 场景 RT 走 MSAA（参考 high 4× / medium 2×），FXAA 仍作为兜底。
    const scene = this.makeRT(
      sizes.scene.width,
      sizes.scene.height,
      true,
      msaaSamples(quality, this.webgl2),
    );
    const composite = this.makeRT(sizes.scene.width, sizes.scene.height);
    const ldr = this.makeRT(sizes.scene.width, sizes.scene.height);

    const aoTmp = this.makeRT(sizes.half.width, sizes.half.height);
    const ao = this.makeRT(sizes.half.width, sizes.half.height);
    const volTmp = this.makeRT(sizes.half.width, sizes.half.height);
    const vol = this.makeRT(sizes.half.width, sizes.half.height);

    // down / up 都按「绘制顺序」编号：down 由大到小，up 由小到大。
    // 因此 rtDown[i] 与 rtUp[n-2-i] 同尺寸，最终 bloom 落在 rtUp[last]，
    // 数组下标与绘制次序一一对应（不再用倒序下标去反推目标）。
    const down: THREE.WebGLRenderTarget[] = [];
    const up: THREE.WebGLRenderTarget[] = [];
    for (let i = 0; i < sizes.bloom.length; i++) {
      const level = sizes.bloom[i];
      down.push(this.makeRT(level.width, level.height));
    }
    for (let i = sizes.bloom.length - 2; i >= 0; i--) {
      const level = sizes.bloom[i];
      up.push(this.makeRT(level.width, level.height));
    }

    const streakA = this.makeRT(sizes.streak.width, sizes.streak.height);
    const streakB = this.makeRT(sizes.streak.width, sizes.streak.height);
    const reflect = this.makeRT(
      sizes.reflection.width,
      sizes.reflection.height,
      true,
      0,
      false,
    );
    const sunVis = this.makeRT(sizes.sunVisibility.width, sizes.sunVisibility.height);
    const adaptA = this.makeRT(sizes.adaptation.width, sizes.adaptation.height);
    const adaptB = this.makeRT(sizes.adaptation.width, sizes.adaptation.height);

    this.targets = {
      scene,
      composite,
      ldr,
      aoTmp,
      ao,
      volTmp,
      vol,
      down,
      up,
      streakA,
      streakB,
      reflect,
      sunVis,
      adaptA,
      adaptB,
    };
    return this.targets;
  }

  dispose(): void {
    const targets = this.targets;
    if (!targets) return;
    const all = [
      targets.scene,
      targets.composite,
      targets.ldr,
      targets.aoTmp,
      targets.ao,
      targets.volTmp,
      targets.vol,
      targets.streakA,
      targets.streakB,
      targets.reflect,
      targets.sunVis,
      targets.adaptA,
      targets.adaptB,
      ...targets.down,
      ...targets.up,
    ];
    for (const rt of all) rt.dispose();
    this.targets = undefined;
  }

  private makeRT(
    width: number,
    height: number,
    depth = false,
    samples = 0,
    depthTexture = depth,
  ): THREE.WebGLRenderTarget {
    const rt = new THREE.WebGLRenderTarget(Math.max(1, width), Math.max(1, height), {
      type: this.hdr ? THREE.HalfFloatType : THREE.UnsignedByteType,
      format: THREE.RGBAFormat,
      minFilter: THREE.LinearFilter,
      magFilter: THREE.LinearFilter,
      depthBuffer: depth,
      stencilBuffer: false,
      generateMipmaps: false,
      samples,
    });
    if (depthTexture) {
      const dt = new THREE.DepthTexture(Math.max(1, width), Math.max(1, height));
      dt.type = THREE.UnsignedIntType;
      rt.depthTexture = dt;
    }
    return rt;
  }
}

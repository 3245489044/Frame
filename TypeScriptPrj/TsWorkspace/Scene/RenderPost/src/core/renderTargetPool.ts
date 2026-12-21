import * as THREE from 'three';
import type { Quality } from '../quality.js';
import {
  computeRenderTargetSizes,
  msaaSamples,
} from './renderTargetPolicy.js';
import { E_TARGET_MISSING, RenderPostError } from './errors.js';

/**
 * 目标池快照。
 *
 * 字段可选：FrameGraph 只申请图上用到的目标（`required`），未申请的字段为 `undefined`，
 * 访问未分配目标会让错误在接线期直接暴露，而不是拿一个空 RT 画出黑屏。
 */
export interface RenderTargets {
  scene?: THREE.WebGLRenderTarget;
  composite?: THREE.WebGLRenderTarget;
  ldr?: THREE.WebGLRenderTarget;
  aoTmp?: THREE.WebGLRenderTarget;
  ao?: THREE.WebGLRenderTarget;
  volTmp?: THREE.WebGLRenderTarget;
  vol?: THREE.WebGLRenderTarget;
  down?: THREE.WebGLRenderTarget[];
  up?: THREE.WebGLRenderTarget[];
  streakA?: THREE.WebGLRenderTarget;
  streakB?: THREE.WebGLRenderTarget;
  reflect?: THREE.WebGLRenderTarget;
  sunVis?: THREE.WebGLRenderTarget;
  adaptA?: THREE.WebGLRenderTarget;
  adaptB?: THREE.WebGLRenderTarget;
}

/** 单例（非数组）目标名；`down`/`up` 是链式数组，另走 `downAt`/`upAt`。 */
export type ScalarTargetName =
  | 'scene'
  | 'composite'
  | 'ldr'
  | 'aoTmp'
  | 'ao'
  | 'volTmp'
  | 'vol'
  | 'streakA'
  | 'streakB'
  | 'reflect'
  | 'sunVis'
  | 'adaptA'
  | 'adaptB';

const SCALAR_TARGET_NAMES: readonly ScalarTargetName[] = [
  'scene',
  'composite',
  'ldr',
  'aoTmp',
  'ao',
  'volTmp',
  'vol',
  'streakA',
  'streakB',
  'reflect',
  'sunVis',
  'adaptA',
  'adaptB',
];

/** 目标池全部可申请名（含链式 `down`/`up`）；测试与诊断用。 */
export type RenderTargetName = ScalarTargetName | 'down' | 'up';

/**
 * 后处理渲染目标的唯一归属地：创建、重建、释放都在这里。
 *
 * 纪律（03-B）：Pass 不得自行 new/dispose RT，只按名从池快照里取；
 * 池自身记存活表，`liveCount` 供测试断言「连续多帧无泄漏、dispose 后归零」。
 */
export class RenderTargetPool {
  private targets?: RenderTargets;
  private readonly live = new Set<THREE.WebGLRenderTarget>();
  private built: RenderTargetName[] = [];

  constructor(
    private readonly hdr: boolean,
    private readonly webgl2: boolean,
  ) {}

  get current(): RenderTargets | undefined {
    return this.targets;
  }

  /** 当前存活 RT 数量（含 MSAA 目标与链式层）；dispose 后必为 0。 */
  get liveCount(): number {
    return this.live.size;
  }

  /** 最近一次 rebuild 实际分配了哪些目标名（按需分配的自证）。 */
  get builtTargets(): readonly RenderTargetName[] {
    return this.built;
  }

  /** 按名取单例目标；池未建或该目标未分配时抛错，避免拿到 undefined 后一路 NaN。 */
  get(name: ScalarTargetName): THREE.WebGLRenderTarget {
    const targets = this.targets;
    if (!targets) throw new RenderPostError('render-post/target-pool-empty', 'rebuild() 未调用');
    const target = targets[name];
    if (!target) {
      throw new RenderPostError(E_TARGET_MISSING, `目标 "${name}" 未分配（FrameGraph 未申请）`);
    }
    return target;
  }

  downAt(index: number): THREE.WebGLRenderTarget {
    const targets = this.targets;
    if (!targets) throw new RenderPostError('render-post/target-pool-empty', 'rebuild() 未调用');
    const rt = targets.down?.[index];
    if (!rt) throw new RenderPostError('render-post/target-index', `down[${index}]`);
    return rt;
  }

  upAt(index: number): THREE.WebGLRenderTarget {
    const targets = this.targets;
    if (!targets) throw new RenderPostError('render-post/target-pool-empty', 'rebuild() 未调用');
    const rt = targets.up?.[index];
    if (!rt) throw new RenderPostError('render-post/target-index', `up[${index}]`);
    return rt;
  }

  /**
   * 重建目标池。
   *
   * `required` 缺省 = 全量分配（旧调用 / 诊断用）；传集合时只分配集合内目标。
   * 链式 `down`/`up` 只要申请其中任意一个就成对建齐（链本身是一个整体）。
   */
  rebuild(
    width: number,
    height: number,
    quality: Quality,
    required?: ReadonlySet<string>,
  ): RenderTargets {
    this.dispose();
    const sizes = computeRenderTargetSizes(width, height, quality);
    const need = (name: RenderTargetName): boolean => required === undefined || required.has(name);
    const mapped: Partial<RenderTargets> = {};
    const built: RenderTargetName[] = [];

    // 场景 RT 走 MSAA（参考 high 4× / medium 2×），FXAA 仍作为兜底。
    if (need('scene')) {
      mapped.scene = this.makeRT(
        sizes.scene.width,
        sizes.scene.height,
        true,
        msaaSamples(quality, this.webgl2),
      );
      built.push('scene');
    }
    if (need('composite')) {
      mapped.composite = this.makeRT(sizes.scene.width, sizes.scene.height);
      built.push('composite');
    }
    if (need('ldr')) {
      mapped.ldr = this.makeRT(sizes.scene.width, sizes.scene.height);
      built.push('ldr');
    }
    if (need('aoTmp')) {
      mapped.aoTmp = this.makeRT(sizes.half.width, sizes.half.height);
      built.push('aoTmp');
    }
    if (need('ao')) {
      mapped.ao = this.makeRT(sizes.half.width, sizes.half.height);
      built.push('ao');
    }
    if (need('volTmp')) {
      mapped.volTmp = this.makeRT(sizes.half.width, sizes.half.height);
      built.push('volTmp');
    }
    if (need('vol')) {
      mapped.vol = this.makeRT(sizes.half.width, sizes.half.height);
      built.push('vol');
    }

    // down / up 都按「绘制顺序」编号：down 由大到小，up 由小到大。
    // 因此 rtDown[i] 与 rtUp[n-2-i] 同尺寸，最终 bloom 落在 rtUp[last]，
    // 数组下标与绘制次序一一对应（不再用倒序下标去反推目标）。
    if (need('down') || need('up')) {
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
      mapped.down = down;
      mapped.up = up;
      built.push('down', 'up');
    }
    if (need('streakA')) {
      mapped.streakA = this.makeRT(sizes.streak.width, sizes.streak.height);
      built.push('streakA');
    }
    if (need('streakB')) {
      mapped.streakB = this.makeRT(sizes.streak.width, sizes.streak.height);
      built.push('streakB');
    }
    if (need('reflect')) {
      mapped.reflect = this.makeRT(
        sizes.reflection.width,
        sizes.reflection.height,
        true,
        0,
        false,
      );
      built.push('reflect');
    }
    if (need('sunVis')) {
      mapped.sunVis = this.makeRT(sizes.sunVisibility.width, sizes.sunVisibility.height);
      built.push('sunVis');
    }
    if (need('adaptA')) {
      mapped.adaptA = this.makeRT(sizes.adaptation.width, sizes.adaptation.height);
      built.push('adaptA');
    }
    if (need('adaptB')) {
      mapped.adaptB = this.makeRT(sizes.adaptation.width, sizes.adaptation.height);
      built.push('adaptB');
    }

    this.targets = mapped;
    this.built = built;
    return mapped;
  }

  dispose(): void {
    for (const rt of this.live) rt.dispose();
    this.live.clear();
    this.targets = undefined;
    this.built = [];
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
    this.live.add(rt);
    return rt;
  }
}

/** 目标名清单（与 renderTargetPolicy 档位字段一致）；测试与调试用。 */
export const RENDER_TARGET_NAMES: readonly ScalarTargetName[] = SCALAR_TARGET_NAMES;
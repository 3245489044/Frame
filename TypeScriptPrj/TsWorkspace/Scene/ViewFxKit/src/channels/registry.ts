/**
 * 特效注册表：登记每种特效的通道策略，提供策略查询与挂载契约。
 *
 * 框架不创建特效 mesh；适配层根据查询到的 ChannelPolicy 设置材质，
 * 并按 renderOrder 区间提交，避免特效与不透明枪模叠放顺序靠约定。
 */

import {
  CHANNEL_POLICIES,
  type ChannelPolicy,
  type FxDescriptor,
  type MaterialChannel,
} from './types.js';

/** 可挂载特效节点的最小结构（与 THREE.Object3D 兼容）。 */
export interface FxNode {
  readonly children: readonly FxNode[];
  renderOrder: number;
  visible: boolean;
  material?: FxMaterial | FxMaterial[];
}

/** 可应用通道策略的最小材质结构。 */
export interface FxMaterial {
  transparent: boolean;
  opacity: number;
  depthWrite: boolean;
  depthTest: boolean;
  alphaTest: number;
  side: number;
  blending: number;
  fog: boolean;
}

/** 内置特效默认策略表（kind → 通道）。 */
const BUILTIN_DEFAULTS: Record<string, MaterialChannel> = {
  muzzle: 'transparent',
  smoke: 'transparent',
  shell: 'opaque',
  tracer: 'transparent',
  ring: 'transparent',
  glow: 'transparent',
};

export class ViewFxRegistry {
  private readonly policies = new Map<string, ChannelPolicy>();

  constructor() {
    for (const [kind, channel] of Object.entries(BUILTIN_DEFAULTS)) {
      this.policies.set(kind, CHANNEL_POLICIES[channel]);
    }
  }

  /** 登记或覆盖一种特效的通道策略。 */
  register(descriptor: FxDescriptor): void {
    const base = CHANNEL_POLICIES[descriptor.channel];
    this.policies.set(descriptor.kind, {
      channel: descriptor.channel,
      depthWrite: descriptor.depthWrite ?? base.depthWrite,
      depthTest: descriptor.depthTest ?? base.depthTest,
      alphaTest: descriptor.alphaTest ?? base.alphaTest,
      blending: descriptor.blending ?? base.blending,
      renderOrder: descriptor.renderOrder ?? base.renderOrder,
      fog: descriptor.fog ?? base.fog,
    });
  }

  /** 查询某种特效的通道策略；未登记时回落到不透明通道。 */
  descriptor(kind: string): ChannelPolicy {
    return this.policies.get(kind) ?? CHANNEL_POLICIES.opaque;
  }

  /**
   * 把策略应用到材质，并设置节点 renderOrder。
   * 适配层在创建特效 mesh 后调用；返回该通道策略。
   */
  attach(node: FxNode, kind: string, material?: FxMaterial): ChannelPolicy {
    const policy = this.descriptor(kind);
    node.renderOrder = policy.renderOrder;

    if (material) {
      material.transparent = policy.channel === 'transparent';
      material.depthWrite = policy.depthWrite;
      material.depthTest = policy.depthTest;
      material.alphaTest = policy.alphaTest;
      material.fog = policy.fog;
      // blending 数值由适配层按 BlendMode 映射；框架只给语义标记。
    }
    return policy;
  }

  /** 列出已登记的特效种类。 */
  kinds(): readonly string[] {
    return [...this.policies.keys()];
  }
}

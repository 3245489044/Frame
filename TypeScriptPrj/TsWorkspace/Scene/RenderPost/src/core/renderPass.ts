/**
 * RenderPass 契约。
 *
 * 一帧内 Pass 只见 `FrameContext`：引擎资源（renderer/camera/sun）、时间与尺寸、
 * 目标池快照、只读玩法态，以及命名纹理句柄 `inputs` / `outputs`。
 * Pass 之间不再直接互传渲染目标 —— 谁产出、谁消费都靠句柄名对接，
 * 具体名字见 `core/postHandles.ts`。
 *
 * 状态机（四态）：`enabled` 表示本帧是否参与（Pass 自身短路，管线不据此跳过，
 * 以免漏掉「关闭时也要写回退句柄」的 Pass，例如 Bloom）；`resize` 只重建自身资源；
 * `execute` 只读 ctx 并写 outputs；`dispose` 释放自身材质/几何。
 */

import type * as THREE from 'three';
import type { RenderTargets } from './renderTargetPool.js';
import { E_INPUT_MISSING, RenderPostError } from './errors.js';

/** 一帧渲染上下文：Pass 只读；纹理结果写进 `outputs`，由管线在下一级合并。 */
export interface FrameContext {
  readonly renderer: THREE.WebGLRenderer;
  readonly camera: THREE.PerspectiveCamera;
  /** 第一人称武器层相机（仅覆盖层渲染用）。 */
  readonly viewCamera: THREE.PerspectiveCamera;
  /** 主方向光：体积光/太阳可见度/镜头光晕的太阳参数来源。 */
  readonly sun: THREE.DirectionalLight;
  /** 帧秒数（dt）。 */
  readonly dt: number;
  /** 帧累计时间。 */
  readonly time: number;
  /** 当前帧尺寸（CSS 像素）。 */
  readonly width: number;
  readonly height: number;
  /** 后处理目标池快照；Pass 按 `RenderTargets` 字段名取用，不得自行分配/释放 RT。 */
  readonly targets: RenderTargets;
  /** 玩法态输入（damage/lowHealth/ads 等）；Pass 只按键读取，不解释语义、不写回。 */
  readonly state: Readonly<Record<string, number>>;
  /** 命名输入纹理（sceneColor/sceneDepth/ao/volumetric/bloom/...）。 */
  readonly inputs: Readonly<Record<string, THREE.Texture | null>>;
  /** 命名输出纹理句柄；管线在 execute 后合并进后续 Pass 的 inputs。 */
  readonly outputs: Record<string, THREE.Texture | null>;
  /** 当前曝光值（管线持有，调色阶段用）。 */
  readonly exposure: number;
  /** Bloom / 拉丝强度（Bloom 产出的标量，调色阶段用）。 */
  readonly bloomStrength: number;
  readonly streakStrength: number;
  /** 太阳屏幕坐标（UV，管线算）。 */
  readonly sunScreen: THREE.Vector2;
  /** 太阳可见度（0..1，管线算）。 */
  readonly sunStrength: number;
  /** 屏幕空间运动向量（UV，管线算）。 */
  readonly motion: THREE.Vector2;
}

/** 取必需输入纹理；缺失即抛稳定 code，不返回 null 让下游画出黑屏。 */
export function requireInput(ctx: FrameContext, name: string): THREE.Texture {
  const texture = ctx.inputs[name];
  if (!texture) throw new RenderPostError(E_INPUT_MISSING, name);
  return texture;
}

/** 取可缺省输入纹理：本帧该效果未产出时返回 null（消费方按「关闭」处理）。 */
export function optionalInput(ctx: FrameContext, name: string): THREE.Texture | null {
  return ctx.inputs[name] ?? null;
}

/** 写输出句柄；null 表示本帧该通道未产出。 */
export function writeOutput(
  ctx: FrameContext,
  name: string,
  texture: THREE.Texture | null,
): void {
  ctx.outputs[name] = texture;
}

/** 读玩法态按键值；缺失或非有限数一律给 `fallback`（默认 0），避免 NaN 传播到 uniform。 */
export function readState(ctx: FrameContext, key: string, fallback = 0): number {
  const value = ctx.state[key];
  return Number.isFinite(value) ? value : fallback;
}

/** Pass 能力标记：是否需要深度、是否写 HDR。 */
export interface PassCapabilities {
  readonly needsDepth?: boolean;
  readonly writesHdr?: boolean;
}

/** 统一 Pass 接口；未实现 execute 的历史组件走 `wrapLegacyPass` 适配。 */
export interface RenderPass {
  readonly name: string;
  readonly capabilities?: PassCapabilities;
  /** 本帧是否参与；由管线按画质档位设置，Pass 自身按此短路。 */
  enabled: boolean;
  /** 质量/尺寸变化时重建自身资源；无资源则空实现。 */
  resize(width: number, height: number): void;
  /** 执行本 Pass；输入从 ctx.inputs 读，结果写 ctx.outputs。 */
  execute(ctx: FrameContext): void;
  /** 释放自身持有材质/几何；共享资源由管线按引用计数归还。 */
  dispose(): void;
}

/** 兼容包装：把闭包式旧 `render(ctx)` 适配成 RenderPass。 */
export function wrapLegacyPass(
  name: string,
  render: (ctx: FrameContext) => void,
  dispose: () => void,
  capabilities?: PassCapabilities,
): RenderPass {
  return {
    name,
    capabilities,
    enabled: true,
    resize() {
      // 旧实现尺寸在 execute 内从 ctx.targets 读取；无独立重建逻辑。
    },
    execute(ctx) {
      render(ctx);
    },
    dispose,
  };
}

/**
 * RenderPass 契约（R3 前置骨架）。
 *
 * 现状：各 Pass 已是独立类，持有自身 ShaderMaterial 并实现 `dispose()`；但调度顺序、
 * 输入纹理、临时目标都由 `PostPipeline.render` 手工串联，Pass 之间直接互传对象。
 *
 * 本模块先把接口边界定下来，不重写任何 Pass 算法：
 * - `RenderPass`：enabled / resize / execute / dispose 四态；
 * - `FrameContext`：一帧内只读渲染资源（renderer、相机、时间、输入输出句柄、临时目标）。
 *
 * 第一版各 Pass 仍保留自己的 `render(...)` 签名；`execute(ctx)` 作为兼容包装，
 * 后续批次再把参数收进 ctx.inputs / ctx.outputs。
 */

import type * as THREE from "three";
import type { RenderTargets } from "./renderTargetPool.js";

/** 一帧渲染上下文：Pass 只读取用，不在这里分配/释放 RT。 */
export interface FrameContext {
  readonly renderer: THREE.WebGLRenderer;
  readonly camera: THREE.PerspectiveCamera;
  readonly viewCamera: THREE.PerspectiveCamera;
  /** 帧秒数（dt）。 */
  readonly dt: number;
  /** 帧累计时间。 */
  readonly time: number;
  /** 当前帧尺寸（CSS 像素）。 */
  readonly width: number;
  readonly height: number;
  /** 后处理目标池快照；Pass 按名取句柄。 */
  readonly targets: RenderTargets;
  /** 产品态输入（damage/lowHealth/ads 等）；Pass 只读取用，不写回。 */
  readonly state: Readonly<Record<string, number>>;
  /** 命名输入纹理（sceneColor/sceneDepth/ao/volumetric/bloom/...）。 */
  readonly inputs: Readonly<Record<string, THREE.Texture | null>>;
  /** 命名输出纹理句柄，由管线在 execute 后回收。 */
  readonly outputs: Record<string, THREE.Texture | null>;
}

/** Pass 能力标记：是否需要深度、是否写 HDR。 */
export interface PassCapabilities {
  readonly needsDepth?: boolean;
  readonly writesHdr?: boolean;
}

/** 统一 Pass 接口；现有类逐步实现，未实现 execute 的走兼容包装。 */
export interface RenderPass {
  readonly name: string;
  readonly capabilities?: PassCapabilities;
  /** 质量/尺寸变化时重建自身资源；无资源则空实现。 */
  resize(width: number, height: number): void;
  /** 执行本 Pass；输入从 ctx.inputs 读，结果写 ctx.outputs。 */
  execute(ctx: FrameContext): void;
  /** 释放自身持有材质/几何/RT；共享资源由管线池统一释放。 */
  dispose(): void;
}

/** 兼容包装：把现有 `render(...)` 签名适配成 RenderPass。 */
export function wrapLegacyPass(
  name: string,
  render: (ctx: FrameContext) => void,
  dispose: () => void,
  capabilities?: PassCapabilities,
): RenderPass {
  return {
    name,
    capabilities,
    resize() {
      // 现有 Pass 的尺寸在 render 内从 targets 读取；无独立重建逻辑。
    },
    execute(ctx) {
      render(ctx);
    },
    dispose,
  };
}

/**
 * ViewFxKit — 视图层特效通道注册表（引擎无关部分）。
 *
 * 两件事：
 * 1. 材质通道分类（opaque / alphaTest / transparent）与深度/排序策略；
 * 2. 特效注册、策略查询与挂载契约。
 *
 * 框架不创建特效 mesh；适配层按策略设置材质与 renderOrder。
 * 只依赖 `scene-framework` 的数值原语，不 import THREE、不碰 DOM。
 */

// ─── 通道类型与策略 ──────────────────────────────────────────

export type {
  BlendMode,
  ChannelPolicy,
  FxDescriptor,
  FxKind,
  MaterialChannel,
} from './channels/types.js';
export { CHANNEL_POLICIES } from './channels/types.js';

// ─── 注册表 ──────────────────────────────────────────────────

export { ViewFxRegistry } from './channels/registry.js';
export type { FxMaterial, FxNode } from './channels/registry.js';

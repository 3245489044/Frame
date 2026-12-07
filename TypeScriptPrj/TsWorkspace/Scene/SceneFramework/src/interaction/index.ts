/**
 * InteractionKit 公共入口：纯数据 + 纯逻辑，不依赖 THREE、DOM 或任何产品内容。
 *
 * 产品侧只需要做三件事：把世界折成 InteractionSpec、每帧提供 InteractionView、
 * 为每种 kind 注册 handler。
 */

export type {
  CancelPolicy,
  FocusResult,
  FocusStatus,
  InteractionEntry,
  InteractionMode,
  InteractionPoint,
  InteractionSpec,
  InteractionView,
} from "./types.js";
export { InteractionRegistry } from "./registry.js";
export { resolveFocus } from "./resolver.js";
export { InteractionController } from "./controller.js";
export type { InteractionEvents, InteractionTick } from "./controller.js";

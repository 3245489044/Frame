/**
 * 摘要钩子：声明哪些产物进入结构摘要、哪些进入内容摘要。
 *
 * 内核不决定字段剥离口径；接入域在钩子内给定参与摘要的字段白名单与剥离规则。
 * 结构/内容双摘要分离是为了证明"改内容不动结构"，该原则由域侧钩子保持。
 */

import type { ContextMap, GenerationContext } from "./context.js";

export interface DigestHook<K extends ContextMap = ContextMap> {
  /** 进入结构摘要的产物（几何与围合结构）。 */
  structuralParts(ctx: GenerationContext<K>): Record<string, unknown>;
  /** 进入内容摘要的产物（物件、锚点等内容归属）。 */
  contentParts(ctx: GenerationContext<K>): Record<string, unknown>;
}

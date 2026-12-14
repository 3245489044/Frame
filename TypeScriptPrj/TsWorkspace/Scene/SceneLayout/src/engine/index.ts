/**
 * 通用编排内核（domain-agnostic）。
 *
 * 只提供调度骨架：上下文黑板、阶段管线、重试循环、候选四步、校验执行器、摘要钩子、
 * 诊断/随机端口。不包含任何房间/门/墙/锚点等布局语义；领域规则经策略与阶段实现注入。
 *
 * 依赖方向：本层只引用 scene-framework，不反向引用布局适配层。
 */

export type { ContextMap, GenerationContext } from "./context.js";
export { ContextImpl } from "./context.js";

export type { EngineStage } from "./pipeline.js";
export { Pipeline } from "./pipeline.js";

export type { RetryPolicy, RetryOptions } from "./retry.js";
export { runWithRetry } from "./retry.js";

export type { Scored, CandidatePipeline } from "./candidate.js";
export { runCandidatePipeline } from "./candidate.js";

export type { Rule } from "./validator.js";
export { ValidatorRunner } from "./validator.js";

export type { DigestHook } from "./digest-hook.js";

export type { DiagnosticPort, DiagnosticMeta, RandomPort } from "./ports.js";
export { BagDiagnosticPort } from "./bag-port.js";

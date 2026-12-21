export { PostPipeline } from './pipeline.js';
export type { PostState, AdaptiveQualityOptions } from './pipeline.js';
export type { PlanarReflectionSink } from './planarReflection.js';
export type { Quality, QualityRank } from './quality.js';
export { qualityBelow, qualityRank, QUALITY_LADDER } from './quality.js';

// 目标池：创建/重建/释放的唯一归属地，按名取用。
export { RenderTargetPool, RENDER_TARGET_NAMES } from './core/renderTargetPool.js';
export type { RenderTargets, ScalarTargetName } from './core/renderTargetPool.js';
export {
  computeRenderTargetSizes,
  msaaSamples,
  planarReflectionScale,
  ssaoPolicy,
} from './core/renderTargetPolicy.js';
export type { SsaoPolicy } from './core/renderTargetPolicy.js';

// 全屏绘制原语。
export { createFullscreenMaterial } from './core/fullscreen.js';
export type { FullscreenDraw } from './core/fullscreen.js';

// Pass 契约 + 句柄。
export type {
  FrameContext,
  PassCapabilities,
  RenderPass,
} from './core/renderPass.js';
export {
  optionalInput,
  readState,
  requireInput,
  wrapLegacyPass,
  writeOutput,
} from './core/renderPass.js';
export { POST_HANDLES, isPostHandle } from './core/postHandles.js';
export type { PostHandle } from './core/postHandles.js';

// FrameGraph：声明式 pass 依赖、死 pass 裁剪、按需目标申请。
export { FrameGraph } from './core/frameGraph.js';
export type {
  CompiledFrameGraph,
  CompiledFrameGraphNode,
  FrameGraphCompileOptions,
  FrameGraphInput,
  FrameGraphNode,
  FrameGraphReads,
} from './core/frameGraph.js';

// 稳定错误码。
export { RenderPostError } from './core/errors.js';
export {
  E_INPUT_MISSING,
  E_SHARED_OVER_RELEASE,
  E_SHARED_UNKNOWN,
  E_UNKNOWN_HANDLE,
} from './core/errors.js';

// 共享资源引用计数（显式实例，无模块级单例）。
export {
  RENDER_POST_SHARED_KEYS,
  SharedResourceRegistry,
} from './core/sharedResources.js';
export type { DisposableResource, RenderPostSharedKey } from './core/sharedResources.js';

export * from './shaders/index.js';

// Pass 实现。
export { BloomPass } from './passes/bloomPass.js';
export { CompositePass } from './passes/compositePass.js';
export { DepthBlurPass } from './passes/depthBlurPass.js';
export { ExposurePass } from './passes/exposurePass.js';
export { FinalPass } from './passes/finalPass.js';
export { GRADE_STATE_KEYS, GradePass } from './passes/gradePass.js';
export { SsaoPass } from './passes/ssaoPass.js';
export { SunVisibilityPass } from './passes/sunVisibilityPass.js';
export { VolumetricPass } from './passes/volumetricPass.js';
export { createLensDirt } from './passes/lensDirt.js';

// ShaderPatch：作用域化安装、可卸载。
export {
  DEFAULT_PATCH_SCOPE,
  SHADER_PATCH_USERDATA_KEY,
  applyShaderPatch,
  injectWorldSpace,
  listShaderPatchScopes,
  restoreAllShaderPatches,
  restoreShaderPatch,
} from './shaderPatch.js';
export type { PatchChunk, ShaderPatch, WorldSpaceInjection } from './shaderPatch.js';

export { ShadowBudget } from './shadowBudget.js';
export { ShadowRegion } from './shadowRegion.js';
export { ShadowWindow } from './shadowWindow.js';
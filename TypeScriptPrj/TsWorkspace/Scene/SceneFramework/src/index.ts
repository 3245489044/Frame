/**
 * SceneFramework — 纯核心公共入口。
 *
 * 本包只承载与引擎无关的声明式场景能力：SceneDecl、loc 受控词表、loc → placement
 * 反解、ScenePlan、校验与诊断。不依赖 THREE、DOM、Canvas 或 WebGL。
 *
 * 数据流：
 *   SceneDecl + LocProvider(seed/ctx) → validate → resolve(loc → placements)
 *   → join(node × placement) → ScenePlan（objects / colliders / anchors / diagnostics）
 */

// ─── 声明契约 ────────────────────────────────────────────────

export type {
  AnchorDecl,
  ColliderDecl,
  LocDecl,
  NodeDecl,
  PlacementDecl,
  SceneDecl,
  TransformDecl,
} from "./decl.js";

// ─── 诊断 ────────────────────────────────────────────────────

export { DiagnosticBag, DiagnosticCode } from "./diagnostics.js";
export type { Diagnostic, DiagnosticCodeName, DiagnosticSeverity } from "./diagnostics.js";

// ─── loc 反解 ────────────────────────────────────────────────

export type {
  LocContext,
  LocProvider,
  LocResolution,
  ResolvedPlacement,
} from "./loc/provider.js";
export { DeclaredLocProvider } from "./loc/declared.js";
export { CompositeLocProvider, ProceduralLocProvider } from "./loc/procedural.js";
export type {
  CustomLocRule,
  LineLocRule,
  ProceduralLocRule,
  ProceduralRuleSet,
  ScatterLocRule,
  SeriesLocRule,
} from "./loc/procedural.js";

// ─── 计划 ────────────────────────────────────────────────────

export type {
  ScenePlan,
  ScenePlanAnchor,
  ScenePlanCollider,
  ScenePlanObject,
} from "./plan.js";
export { planScene, ScenePlanner } from "./planner.js";
export type { ScenePlannerOptions } from "./planner.js";

// ─── 校验 ────────────────────────────────────────────────────

export { validateSceneDecl } from "./validation.js";

// ─── 数学 ────────────────────────────────────────────────────

export type { Mat4, Transform } from "./math/mat4.js";
export {
  mat4Compose,
  mat4Equals,
  mat4FromTransform,
  mat4Identity,
  mat4Multiply,
  mat4TransformDirection,
  mat4TransformPoint,
  mat4Translation,
} from "./math/mat4.js";
export type { Quat } from "./math/quat.js";
export {
  quatEquals,
  quatFromEuler,
  quatIdentity,
  quatMultiply,
  quatNormalize,
  quatRotate,
} from "./math/quat.js";
export type { Vec3, Vec3Input } from "./math/vec3.js";
export {
  toVec3,
  vadd,
  vcross,
  vdot,
  vequals,
  vlength,
  vmul,
  vnormalize,
  vscale,
  vsub,
  vec3,
} from "./math/vec3.js";
export type { Aabb } from "./math/aabb.js";
export { aabbEquals, aabbFromBox } from "./math/aabb.js";

// ─── 过程化 ──────────────────────────────────────────────────

export type { Rng } from "./procedural/rng.js";
export { createRng, hashSeed } from "./procedural/rng.js";
export {
  clamp01,
  fbm2,
  hash21,
  mixN,
  noise2,
  smooth01,
  tileFbm,
  toSRGB,
} from "./procedural/noise.js";
export type { BakedPixels, SurfaceSample } from "./procedural/surface.js";
export { bakeMapPixels } from "./procedural/surface.js";
export type { PresetFactory, Rgb, SurfaceFn } from "./procedural/presets.js";
export {
  SURFACE_PRESET_NAMES,
  SURFACE_PRESETS,
  asphaltSample,
  corrugatedSample,
} from "./procedural/presets.js";
export type { CacheParams, RecipeKey, RecipeKeyInput } from "./procedural/recipeCache.js";
export { RecipeCache, recipeKey } from "./procedural/recipeCache.js";

// ─── 几何契约 ─────────────────────────────────────────────────

export type { BuiltGeometry, BuilderParams, GeometryBuilder } from "./geometry/builder.js";
export { GeometryRegistry } from "./geometry/builder.js";

// ─── 运行时基础 ───────────────────────────────────────────────

export type { Disposable } from "./runtime/disposable.js";
export { disposeAll, isDisposable } from "./runtime/disposable.js";
export type { FrameCallback, LoopOptions } from "./runtime/loop.js";
export { FrameLoop } from "./runtime/loop.js";

// ─── 物理 ────────────────────────────────────────────────────

export { AabbPhysicsWorld } from "./physics/world.js";
export type { MoveResult, RayHit } from "./physics/world.js";

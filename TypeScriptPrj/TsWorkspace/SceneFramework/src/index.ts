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

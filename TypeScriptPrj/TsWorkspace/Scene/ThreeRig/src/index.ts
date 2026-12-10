export {
  alongX,
  alongZ,
  at,
  cylinder,
  place,
  sphere,
  strut,
  torus,
  tube,
  type Placement,
  type Vec3,
} from './rig/primitives.js';
export { SkeletonBuilder, type RigBone, type RigBuild } from './rig/skeleton.js';
export {
  buildSkinnedModel,
  type SkinnedModel,
  type SkinnedModelOptions,
} from './rig/skinned.js';
export { Spring, clamp, lerp, smoothstep, springStep, type SpringState } from './math/spring.js';
export { solveLegIK, type LegSolution } from './math/ik.js';
export {
  GaitPlanner,
  type Foot,
  type FootstepEvent,
  type GaitConfig,
  type GaitInput,
  type GaitLeg,
  type GroundHeight,
} from './anim/gait.js';
export {
  QuadrupedAnimator,
  type QuadrupedBoneNames,
  type QuadrupedConfig,
  type QuadrupedEvent,
  type QuadrupedInput,
  type QuadrupedSprings,
} from './anim/quadruped.js';
export {
  PolypedAnimator,
  type PolypedBoneNames,
  type PolypedConfig,
  type PolypedSprings,
} from './anim/polyped.js';
export {
  BipedAnimator,
  type BipedBoneNames,
  type BipedConfig,
  type BipedEvent,
  type BipedSprings,
} from './anim/biped.js';
export type { RigAnimator } from './anim/rigAnimator.js';
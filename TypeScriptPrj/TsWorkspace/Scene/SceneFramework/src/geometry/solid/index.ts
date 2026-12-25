/**
 * 实体内核 · 公开入口（SceneFramework `src/geometry/solid/`）。
 *
 * 纯函数、零 THREE：由体量盒 + 洞口表直接生成带厚度、带洞、转角合并的水密实体 `SolidMesh`，
 * 输出可直接进 FinishPass。原语：`extrude` / `wallRing` / `slab` / `roofShell` / `openingFrame` / `stair`
 * （外加 `boxSolid` 小实体）。
 */

export type {
  SolidBounds,
  SolidBuildOptions,
  SolidIssue,
  SolidIssueCode,
  SolidMesh,
  SolidMetrics,
  SolidValidation,
  SolidVec2,
  Vec3,
} from "./types.js";
export {
  SOLID_DEGENERATE_AREA,
  SOLID_HARD_EDGE_DEG,
  SOLID_WELD_STEP,
  SolidMeshBuilder,
  computeSharpTags,
  mergeSolidMeshes,
  solidBounds,
  solidMetrics,
  transformSolidMesh,
  validateSolidMesh,
  type SolidRigidTransform,
} from "./mesh.js";
export { boxSolid } from "./box.js";
export { extrude, type ExtrudeOptions } from "./extrude.js";
export { loft, type LoftOptions, type LoftSection } from "./loft.js";
export { sweep, type SweepOptions } from "./sweep.js";
export { revolve, type RevolveOptions } from "./revolve.js";
export {
  subdivideCC,
  type SubdivideCreaseMap,
  type SubdivideOptions,
  type SubdivideMode,
  type SubdivideUvSmooth,
} from "./subdivide.js";
export {
  mirrorSolid,
  arraySolid,
  taperSolid,
  type MirrorSolidOptions,
  type ArraySolidOptions,
  type TaperSolidOptions,
} from "./modify.js";
export { slab, type SlabOptions } from "./slab.js";
export { wallRing, type WallFace, type WallOpening, type WallRingOptions } from "./wallRing.js";
export { roofShell, roofShell as roofDeck, type SolidRoofPlane, type RoofShellOptions, type RoofDeckOptions } from "./roofShell.js";
export {
  openingFrame,
  type OpeningFrameMesh,
  type OpeningFrameOptions,
  type OpeningSize,
  type SashGrid,
} from "./openingFrame.js";
export { stair, type StairOptions } from "./stair.js";
export { signedArea, triangulatePolygon, type Triangulation2D } from "./triangulate2d.js";
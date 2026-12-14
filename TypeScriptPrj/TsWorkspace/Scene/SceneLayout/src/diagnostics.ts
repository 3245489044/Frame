/**
 * 布局诊断码。
 *
 * 复用 scene-framework 的 Diagnostic 结构与 DiagnosticBag，只新增布局自己的稳定码；
 * 所有码以 `layout/` 开头，便于工具链按前缀过滤。未命中一律报告，不静默兜底。
 */

export const LayoutDiagnosticCode = {
  ConfigSeedEmpty: "layout/config-seed-empty",
  ConfigGridInvalid: "layout/config-grid-invalid",
  ConfigRoomSizeInvalid: "layout/config-room-size-invalid",
  ConfigMainPathInvalid: "layout/config-main-path-invalid",
  ConfigBranchInvalid: "layout/config-branch-invalid",
  ConfigWallInvalid: "layout/config-wall-invalid",
  ConfigDoorInvalid: "layout/config-door-invalid",
  ConfigTemplateInvalid: "layout/config-template-invalid",
  ConfigContentInvalid: "layout/config-content-invalid",
  ConfigAssetInvalid: "layout/config-asset-invalid",
  ConfigArchetypeInvalid: "layout/config-archetype-invalid",
  ConfigGroupInvalid: "layout/config-group-invalid",
  ConfigZoneInvalid: "layout/config-zone-invalid",
  ConfigProgramInvalid: "layout/config-program-invalid",
  ConfigPurposeInvalid: "layout/config-purpose-invalid",

  PlanEmpty: "layout/plan-empty",
  RoomOutOfBounds: "layout/room-out-of-bounds",
  RoomOverlap: "layout/room-overlap",
  PathShort: "layout/path-short",
  BranchShort: "layout/branch-short",
  Retried: "layout/retried",
  MissingEntry: "layout/missing-entry",
  MissingExit: "layout/missing-exit",

  DoorUnknownRoom: "layout/door-unknown-room",
  DoorNarrow: "layout/door-narrow",
  DoorOutsideWall: "layout/door-outside-wall",
  Disconnected: "layout/disconnected",
  RoomNoDoor: "layout/room-no-door",

  SpaceOrphan: "layout/space-orphan",
  SpaceMultiGroup: "layout/space-multi-group",
  GroupUnknownSpace: "layout/group-unknown-space",
  GroupOverlap: "layout/group-overlap",
  GroupGap: "layout/group-gap",
  GroupShort: "layout/group-short",
  WallOrphan: "layout/wall-orphan",
  WallRoleMissing: "layout/wall-role-missing",
  WallRoleConflict: "layout/wall-role-conflict",
  WallInvalid: "layout/wall-invalid",
  GroupDisconnected: "layout/group-disconnected",
  GroupSealed: "layout/group-sealed",
  OpeningUnknownSpace: "layout/opening-unknown-space",
  NonGridGeometry: "layout/non-grid-geometry",
  LevelUnreachable: "layout/level-unreachable",

  TemplateNoFit: "layout/template-no-fit",
  PropOutsideRoom: "layout/prop-outside-room",
  PropBlocksDoor: "layout/prop-blocks-door",
  PropNoAsset: "layout/prop-no-asset",
  PropNoSeat: "layout/prop-no-seat",
  PropCoverageBudget: "layout/prop-coverage-budget",
  AnchorOutOfRoom: "layout/anchor-out-of-room",
  AnchorCrowded: "layout/anchor-crowded",
} as const;

export type LayoutDiagnosticCodeName =
  (typeof LayoutDiagnosticCode)[keyof typeof LayoutDiagnosticCode];

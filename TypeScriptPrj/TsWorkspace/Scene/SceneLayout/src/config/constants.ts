/**
 * 配置默认值（无状态常量）。类型契约见 ../config.js。
 */
import type {
  DoorSpec,
  NormalizedGroupSpec,
  NormalizedZoneSpec,
  WallSpec,
} from "../config.js";

export const DEFAULT_WALL: WallSpec = { thickness: 0.25, height: 3 };

export const DEFAULT_DOORS: DoorSpec = { minWidth: 1.2, maxWidth: 2.2 };

export const DEFAULT_BRANCH = {
  count: { min: 1, max: 2 },
  rooms: { min: 1, max: 2 },
} as const;

export const DEFAULT_MARGIN = 1;

export const DEFAULT_GROUP: NormalizedGroupSpec = {
  count: { min: 2, max: 4 },
  spaces: { min: 2, max: 4 },
  gapCells: { min: 2, max: 4 },
  envelope: { width: { min: 10, max: 18 }, depth: { min: 8, max: 16 } },
  shell: { height: 6, roof: "flat", profileKey: "shell" },
  openings: { min: 1, max: 3 },
  levels: { count: { min: 1, max: 1 }, floorHeight: DEFAULT_WALL.height },
};

export const DEFAULT_ZONE: NormalizedZoneSpec = {
  entrySides: ["west"],
  exitSides: ["east"],
  gateWidth: 4,
  anchors: "rooms",
  siteDepth: 4,
};

/** 补齐默认值；不做合法性判断（由 validateLayoutConfig 负责）。 */

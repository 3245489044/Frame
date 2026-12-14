/**
 * 配置规范化：输入 LayoutConfig → 归一化 NormalizedLayoutConfig。
 *
 * 只补默认值、规整区间与标签，不做合法性阻断；校验见 ./validate.ts。
 */
import { normalizeAssets } from "../assignment/assets.js";
import { DEFAULT_ARCHETYPES, DEFAULT_MAX_COVERAGE } from "../assignment/archetype.js";
import { normalizePurpose } from "../assignment/purpose.js";
import { deriveSpatialMetrics } from "../geo/spatial.js";
import { resolveAssetTheme } from "../assignment/theme.js";
import {
  DEFAULT_BRANCH,
  DEFAULT_DOORS,
  DEFAULT_GROUP,
  DEFAULT_MARGIN,
  DEFAULT_WALL,
  DEFAULT_ZONE,
} from "./constants.js";
import type {
  ContentProgramSpec,
  LayoutConfig,
  NormalizedContentProgram,
  NormalizedLayoutConfig,
} from "../config.js";

export function normalizeLayoutConfig(input: LayoutConfig): NormalizedLayoutConfig {
  const doors = input.doors ?? DEFAULT_DOORS;
  // 门缓冲/主脊不再各存一份默认常数：由“代理半径 + 最窄门宽”统一推导。
  const spatial = deriveSpatialMetrics(input.autoLayout?.spatial ?? {}, doors.minWidth);
  const autoLayout = input.autoLayout
    ? {
        enabled: input.autoLayout.enabled ?? true,
        densityScale: input.autoLayout.densityScale ?? 1,
        maxCoverage: input.autoLayout.maxCoverage ?? DEFAULT_MAX_COVERAGE,
        decorDensityScale: input.autoLayout.decorDensityScale ?? 1,
        doorBufferDepth: input.autoLayout.doorBufferDepth ?? spatial.doorBufferDepth,
        spineWidth: input.autoLayout.spineWidth ?? spatial.spineWidth,
        spatial: input.autoLayout.spatial ?? {},
      }
    : undefined;
  const catalog = input.themes;
  const assets = normalizeAssets(input.assets ?? []).map((asset) =>
    catalog ? { ...asset, theme: resolveAssetTheme(asset, catalog) } : asset,
  );

  return {
    seed: input.seed,
    grid: {
      cell: input.grid.cell,
      width: input.grid.width,
      depth: input.grid.depth,
      margin: input.grid.margin ?? DEFAULT_MARGIN,
    },
    room: input.room,
    roomByRole: input.roomByRole ?? {},
    mainPath: input.mainPath,
    branch: input.branch ?? DEFAULT_BRANCH,
    corridors: input.corridors,
    wall: input.wall ?? DEFAULT_WALL,
    doors,
    templates: input.templates ?? [],
    assets,
    themes: catalog,
    archetypes: input.archetypes ?? (autoLayout?.enabled ? DEFAULT_ARCHETYPES : []),
    autoLayout,
    zone: input.zone
      ? {
          entrySides: input.zone.entrySides ?? DEFAULT_ZONE.entrySides,
          exitSides: input.zone.exitSides ?? DEFAULT_ZONE.exitSides,
          gateWidth: input.zone.gateWidth ?? DEFAULT_ZONE.gateWidth,
          anchors: input.zone.anchors ?? DEFAULT_ZONE.anchors,
          siteDepth: input.zone.siteDepth ?? DEFAULT_ZONE.siteDepth,
        }
      : undefined,
    groups: input.groups
      ? {
          count: input.groups.count,
          spaces: input.groups.spaces,
          gapCells: input.groups.gapCells,
          envelope: {
            width: input.groups.envelope?.width ?? DEFAULT_GROUP.envelope.width,
            depth: input.groups.envelope?.depth ?? DEFAULT_GROUP.envelope.depth,
          },
          shell: {
            height: input.groups.shell?.height ?? DEFAULT_GROUP.shell.height,
            roof: input.groups.shell?.roof ?? DEFAULT_GROUP.shell.roof,
            profileKey: input.groups.shell?.profileKey ?? DEFAULT_GROUP.shell.profileKey,
          },
          openings: {
            min: input.groups.openings?.min ?? DEFAULT_GROUP.openings.min,
            max: input.groups.openings?.max ?? DEFAULT_GROUP.openings.max,
            ...(input.groups.openings?.levels ? { levels: [...input.groups.openings.levels] } : {}),
          },
          levels: {
            count: input.groups.levels?.count ?? DEFAULT_GROUP.levels.count,
            floorHeight:
              input.groups.levels?.floorHeight ?? (input.wall?.height ?? DEFAULT_WALL.height),
          },
        }
      : undefined,
    loot: input.loot,
    spawn: input.spawn,
    decor: input.decor,
    contentPrograms: input.contentPrograms?.map(normalizeContentProgram),
    purposes: input.purposes?.map(normalizePurpose),
    contentRegions: input.contentRegions ?? [],
  };
}

function normalizeContentProgram(spec: ContentProgramSpec): NormalizedContentProgram {
  return {
    id: spec.id,
    weight: spec.weight ?? 1,
    roles: spec.roles,
    exclusive: spec.exclusive,
    loot: spec.loot,
    spawn: spec.spawn,
    densityScale: spec.densityScale,
    minSeparation: spec.minSeparation ?? 0,
    data: spec.data,
    opening: spec.opening,
  };
}

/** 配置校验：任何一条 error 都会阻断生成（不产出半套布局）。 */

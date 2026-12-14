/**
 * 配置校验：任何一条 error 都会阻断生成（不产出半套布局）。
 * 类型契约见 ../config.js；规范化见 ./normalize.ts。
 */
import { DiagnosticBag, type Diagnostic } from "scene-framework";
import { validateAssets } from "../assignment/assets.js";
import { validateArchetypes } from "../assignment/archetype.js";
import { LayoutDiagnosticCode } from "../diagnostics.js";
import { validatePurposes } from "../assignment/purpose.js";
import { ROOF_STYLES } from "../plan.js";
import type { CountRange } from "../types.js";
import { roundTo } from "../util/num.js";
import type { NormalizedLayoutConfig } from "../config.js";

export function validateLayoutConfig(config: NormalizedLayoutConfig): Diagnostic[] {
  const bag = new DiagnosticBag();
  const { grid, room, mainPath, branch, wall, doors } = config;

  if (config.seed === "" || (typeof config.seed === "number" && !Number.isFinite(config.seed))) {
    bag.error(LayoutDiagnosticCode.ConfigSeedEmpty, "seed 不能为空或非有限数", { path: "seed" });
  }

  const gridOk =
    Number.isFinite(grid.cell) &&
    grid.cell > 0 &&
    Number.isInteger(grid.width) &&
    grid.width >= 2 &&
    Number.isInteger(grid.depth) &&
    grid.depth >= 2 &&
    Number.isInteger(grid.margin) &&
    grid.margin >= 0;
  if (!gridOk) {
    bag.error(
      LayoutDiagnosticCode.ConfigGridInvalid,
      `grid 非法：cell 必须 > 0，width/depth 必须是 ≥ 2 的整数，margin 必须是 ≥ 0 的整数（当前 cell=${grid.cell} width=${grid.width} depth=${grid.depth} margin=${grid.margin}）`,
      { path: "grid" },
    );
  }

  const sizeOk =
    isPositiveInt(room.min[0]) &&
    isPositiveInt(room.min[1]) &&
    isPositiveInt(room.max[0]) &&
    isPositiveInt(room.max[1]) &&
    room.min[0] <= room.max[0] &&
    room.min[1] <= room.max[1];
  if (!sizeOk) {
    bag.error(LayoutDiagnosticCode.ConfigRoomSizeInvalid, "room 尺寸必须是正整数且 min ≤ max", { path: "room" });
  } else if (gridOk && (room.max[0] + 2 * grid.margin > grid.width || room.max[1] + 2 * grid.margin > grid.depth)) {
    bag.error(
      LayoutDiagnosticCode.ConfigGridInvalid,
      `grid 放不下最大房间：需要 width ≥ ${room.max[0] + 2 * grid.margin}、depth ≥ ${room.max[1] + 2 * grid.margin}`,
      { path: "grid" },
    );
  }

  if (!Number.isInteger(mainPath.min) || !Number.isInteger(mainPath.max) || mainPath.min < 2 || mainPath.max < mainPath.min) {
    bag.error(LayoutDiagnosticCode.ConfigMainPathInvalid, "mainPath 必须是整数区间且 min ≥ 2", { path: "mainPath" });
  }

  if (
    !Number.isInteger(branch.count.min) ||
    !Number.isInteger(branch.count.max) ||
    branch.count.min < 0 ||
    branch.count.max < branch.count.min ||
    !Number.isInteger(branch.rooms.min) ||
    !Number.isInteger(branch.rooms.max) ||
    branch.rooms.min < 0 ||
    branch.rooms.max < branch.rooms.min
  ) {
    bag.error(LayoutDiagnosticCode.ConfigBranchInvalid, "branch.count/rooms 必须是非负整数区间且 min ≤ max", {
      path: "branch",
    });
  }

  for (const [role, spec] of Object.entries(config.roomByRole)) {
    if (!spec) continue;
    if (!isPositiveInt(spec.min[0]) || !isPositiveInt(spec.min[1]) || !isPositiveInt(spec.max[0]) || !isPositiveInt(spec.max[1]) || spec.min[0] > spec.max[0] || spec.min[1] > spec.max[1]) {
      bag.error(LayoutDiagnosticCode.ConfigRoomSizeInvalid, `roomByRole.${role} 尺寸必须是正整数且 min ≤ max`, {
        path: `roomByRole.${role}`,
      });
    }
  }

  if (config.contentPrograms) {
    const seen = new Set<string>();
    for (const program of config.contentPrograms) {
      const path = `contentPrograms.${program.id}`;
      if (!program.id || seen.has(program.id)) {
        bag.error(LayoutDiagnosticCode.ConfigProgramInvalid, `program id 为空或重复：${program.id || "(空)"}`, { path });
        continue;
      }
      seen.add(program.id);
      if (!(program.weight > 0) || !Number.isFinite(program.weight)) {
        bag.error(LayoutDiagnosticCode.ConfigProgramInvalid, `program ${program.id} 的 weight 必须 > 0`, { path });
      }
      if (program.densityScale !== undefined && !(program.densityScale > 0)) {
        bag.error(LayoutDiagnosticCode.ConfigProgramInvalid, `program ${program.id} 的 densityScale 必须 > 0`, { path });
      }
      if (program.exclusive && (!program.roles || program.roles.length === 0)) {
        bag.error(LayoutDiagnosticCode.ConfigProgramInvalid, `program ${program.id} 声明了 exclusive 但没有 roles`, { path });
      }
      if (!Number.isInteger(program.minSeparation) || program.minSeparation < 0) {
        bag.error(LayoutDiagnosticCode.ConfigProgramInvalid, `program ${program.id} 的 minSeparation 必须是非负整数`, { path });
      }
      for (const [key, range] of [
        ["loot", program.loot],
        ["spawn", program.spawn],
      ] as const) {
        if (!range) continue;
        if (!countRangeOk(range, 0)) {
          bag.error(
            LayoutDiagnosticCode.ConfigProgramInvalid,
            `program ${program.id} 的 ${key} 必须是非负整数区间且 min ≤ max`,
            { path },
          );
        }
      }
    }
  }

  if (config.corridors) {
    const { count, width, length } = config.corridors;
    if (!countRangeOk(count, 0) || !countRangeOk(width, 1) || !countRangeOk(length, 2)) {
      bag.error(
        LayoutDiagnosticCode.ConfigBranchInvalid,
        "corridors.count/width/length 必须是整数区间，且 width ≥ 1、length ≥ 2",
        { path: "corridors" },
      );
    }
  }

  if (!(wall.thickness > 0) || !(wall.height > 0) || (gridOk && wall.thickness >= grid.cell)) {
    bag.error(
      LayoutDiagnosticCode.ConfigWallInvalid,
      `wall 非法：thickness 必须 > 0 且小于 cell，height 必须 > 0（当前 ${wall.thickness}/${wall.height}）`,
      { path: "wall" },
    );
  }

  if (!(doors.minWidth > 0) || doors.maxWidth < doors.minWidth) {
    bag.error(LayoutDiagnosticCode.ConfigDoorInvalid, "doors 必须满足 0 < minWidth ≤ maxWidth", { path: "doors" });
  } else if (sizeOk && gridOk) {
    const narrowest = Math.min(room.min[0], room.min[1]) * grid.cell;
    if (doors.maxWidth > narrowest - 0.4) {
      bag.error(
        LayoutDiagnosticCode.ConfigDoorInvalid,
        `doors.maxWidth 超过最小房间可容纳的墙长：上限 ${roundTo(narrowest - 0.4, 3)}`,
        { path: "doors" },
      );
    }
  }

  const templateIds = new Set<string>();
  for (const template of config.templates) {
    if (!template.id || templateIds.has(template.id)) {
      bag.error(LayoutDiagnosticCode.ConfigTemplateInvalid, `模板 id 为空或重复：${template.id}`, { path: "templates" });
      continue;
    }
    templateIds.add(template.id);
    if (!isPositiveInt(template.size[0]) || !isPositiveInt(template.size[1])) {
      bag.error(LayoutDiagnosticCode.ConfigTemplateInvalid, `模板 ${template.id} 的 size 必须是正整数`, {
        path: "templates",
      });
    } else if (sizeOk && (template.size[0] > room.max[0] || template.size[1] > room.max[1])) {
      bag.error(
        LayoutDiagnosticCode.ConfigTemplateInvalid,
        `模板 ${template.id} 的最小尺寸超过 room.max，永远不会被使用`,
        { path: "templates" },
      );
    }
  }

  for (const spec of [config.loot, config.spawn, config.decor]) {
    if (!spec) continue;
    if (!countRangeOk(spec.perRoom, 0)) {
      bag.error(LayoutDiagnosticCode.ConfigContentInvalid, "perRoom 必须是非负整数区间且 min ≤ max", { path: "perRoom" });
    }
  }

  // 资产目录与骨架：模型无关层，单独校验（空目录只告警，不阻断）。
  bag.merge(validateAssets(config.assets));
  bag.merge(validateArchetypes(config.archetypes));
  bag.merge(validatePurposes(config.purposes ?? []));

  if (config.groups) {
    const { count, spaces, gapCells, envelope, shell, openings } = config.groups;
    if (!countRangeOk(count, 1) || !countRangeOk(spaces, 1) || !countRangeOk(gapCells, 1)) {
      bag.error(
        LayoutDiagnosticCode.ConfigGroupInvalid,
        "groups.count/spaces 必须是 ≥ 1 的整数区间，gapCells 必须是 ≥ 1 的整数区间",
        { path: "groups" },
      );
    }
    if (!countRangeOk(envelope.width, 1) || !countRangeOk(envelope.depth, 1)) {
      bag.error(LayoutDiagnosticCode.ConfigGroupInvalid, "groups.envelope.width/depth 必须是 ≥ 1 的整数区间", {
        path: "groups.envelope",
      });
    } else if (sizeOk && (envelope.width.max < room.max[0] || envelope.depth.max < room.max[1])) {
      bag.error(
        LayoutDiagnosticCode.ConfigGroupInvalid,
        `groups.envelope 放不下最大房间：width ≥ ${room.max[0]}、depth ≥ ${room.max[1]}`,
        { path: "groups.envelope" },
      );
    } else if (gridOk && (envelope.width.max + 2 * grid.margin > grid.width || envelope.depth.max + 2 * grid.margin > grid.depth)) {
      bag.error(
        LayoutDiagnosticCode.ConfigGroupInvalid,
        `groups.envelope 超过网格：width ≤ ${grid.width - 2 * grid.margin}、depth ≤ ${grid.depth - 2 * grid.margin}`,
        { path: "groups.envelope" },
      );
    }
    if (!(shell.height > 0) || shell.profileKey.length === 0 || !ROOF_STYLES.includes(shell.roof)) {
      bag.error(LayoutDiagnosticCode.ConfigGroupInvalid, "groups.shell 的 height 必须 > 0、profileKey 非空，roof 必须是合法档", {
        path: "groups.shell",
      });
    }
    if (!countRangeOk(openings, 0)) {
      bag.error(LayoutDiagnosticCode.ConfigGroupInvalid, "groups.openings 必须是非负整数区间且 min ≤ max", {
        path: "groups.openings",
      });
    }
    if (openings.levels && openings.levels.some((level) => !Number.isInteger(level) || level < 0)) {
      bag.error(LayoutDiagnosticCode.ConfigGroupInvalid, "groups.openings.levels 必须是 ≥ 0 的整数层号", {
        path: "groups.openings.levels",
      });
    }
    const levels = config.groups.levels;
    const floorHeight = levels?.floorHeight ?? config.wall?.height ?? 3;
    if (levels && (!countRangeOk(levels.count, 1) || !(floorHeight > 0))) {
      bag.error(LayoutDiagnosticCode.ConfigGroupInvalid, "groups.levels 的 count 必须是 ≥ 1 的整数区间、floorHeight 必须 > 0", {
        path: "groups.levels",
      });
    }
  }

  if (config.zone) {
    const { entrySides, exitSides, gateWidth, siteDepth } = config.zone;
    let sidesOk =
      entrySides.length > 0 &&
      exitSides.length > 0 &&
      entrySides.every((side) => ["west", "east", "north", "south"].includes(side)) &&
      exitSides.every((side) => ["west", "east", "north", "south"].includes(side));
    const seen = new Set<string>();
    for (const side of [...entrySides, ...exitSides]) {
      if (seen.has(side)) sidesOk = false;
      seen.add(side);
    }
    if (!sidesOk) {
      bag.error(LayoutDiagnosticCode.ConfigZoneInvalid, "zone.entrySides/exitSides 必须非空、合法且互不重复", {
        path: "zone",
      });
    }
    if (!(gateWidth > 0)) {
      bag.error(LayoutDiagnosticCode.ConfigZoneInvalid, "zone.gateWidth 必须 > 0", { path: "zone.gateWidth" });
    } else if (gridOk && gateWidth >= Math.min(grid.width, grid.depth) * grid.cell - 4) {
      bag.error(LayoutDiagnosticCode.ConfigZoneInvalid, "zone.gateWidth 相对网格过大", { path: "zone.gateWidth" });
    }
    if (!(siteDepth > 0)) {
      bag.error(LayoutDiagnosticCode.ConfigZoneInvalid, "zone.siteDepth 必须 > 0", { path: "zone.siteDepth" });
    }
  }

  if (config.autoLayout?.enabled) {
    if (!(config.autoLayout.densityScale > 0)) {
      bag.error(LayoutDiagnosticCode.ConfigContentInvalid, "autoLayout.densityScale 必须 > 0", {
        path: "autoLayout.densityScale",
      });
    }
    if (config.autoLayout.maxCoverage <= 0 || config.autoLayout.maxCoverage > 1) {
      bag.error(LayoutDiagnosticCode.ConfigContentInvalid, "autoLayout.maxCoverage 必须落在 (0, 1]", {
        path: "autoLayout.maxCoverage",
      });
    }
    if (config.autoLayout.decorDensityScale !== undefined && !(config.autoLayout.decorDensityScale > 0)) {
      bag.error(LayoutDiagnosticCode.ConfigContentInvalid, "autoLayout.decorDensityScale 必须 > 0", {
        path: "autoLayout.decorDensityScale",
      });
    }
    if (config.autoLayout.doorBufferDepth !== undefined && !(config.autoLayout.doorBufferDepth > 0)) {
      bag.error(LayoutDiagnosticCode.ConfigContentInvalid, "autoLayout.doorBufferDepth 必须 > 0", {
        path: "autoLayout.doorBufferDepth",
      });
    }
    if (config.autoLayout.spineWidth !== undefined && !(config.autoLayout.spineWidth > 0)) {
      bag.error(LayoutDiagnosticCode.ConfigContentInvalid, "autoLayout.spineWidth 必须 > 0", {
        path: "autoLayout.spineWidth",
      });
    }
    const spatial = config.autoLayout.spatial;
    if (spatial?.agentRadius !== undefined && !(spatial.agentRadius > 0)) {
      bag.error(LayoutDiagnosticCode.ConfigContentInvalid, "autoLayout.spatial.agentRadius 必须 > 0", {
        path: "autoLayout.spatial.agentRadius",
      });
    }
    if (spatial?.comfort !== undefined && !(spatial.comfort >= 0)) {
      bag.error(LayoutDiagnosticCode.ConfigContentInvalid, "autoLayout.spatial.comfort 必须 ≥ 0", {
        path: "autoLayout.spatial.comfort",
      });
    }
    if (spatial?.doorWidthMin !== undefined && !(spatial.doorWidthMin > 0)) {
      bag.error(LayoutDiagnosticCode.ConfigContentInvalid, "autoLayout.spatial.doorWidthMin 必须 > 0", {
        path: "autoLayout.spatial.doorWidthMin",
      });
    }
    if (spatial?.guardCandidates !== undefined && !(spatial.guardCandidates >= 1)) {
      bag.error(LayoutDiagnosticCode.ConfigContentInvalid, "autoLayout.spatial.guardCandidates 必须 ≥ 1", {
        path: "autoLayout.spatial.guardCandidates",
      });
    }
    if (config.assets.length === 0) {
      bag.error(
        LayoutDiagnosticCode.ConfigAssetInvalid,
        "autoLayout 已启用但 assets 为空：房间将没有任何道具",
        { path: "assets" },
      );
    }
  }

  return bag.toArray();
}

function isPositiveInt(value: number): boolean {
  return Number.isInteger(value) && value > 0;
}

/** 整数区间校验：min/max 为整数，min ≥ minFloor，且 min ≤ max。 */

function countRangeOk(range: CountRange, minFloor: number): boolean {
  return Number.isInteger(range.min) && Number.isInteger(range.max) && range.min >= minFloor && range.max >= range.min;
}

/**
 * 生成入口：配置 → 房间图 → 门 → 墙 → 模板/散件 → 锚点 → 计划。
 *
 * 两阶段（先图后几何）保持不变：房间图只决定格矩形与门，墙段与物件都由图推导。
 * 生长是随机的，可能因为“上一间正好被围死”提前截断；此时换一条派生流重试，
 * 最多 4 次，取满足主线长度的第一次。重试只依赖 seed 与配置，因此仍然可复现。
 *
 * 分层：网格生长见 `grow.ts`，自动排布/锚点/占地禁区见 `autolayout.ts`；
 * 本文件只负责编排流程、内容/锚点装配与计划兜底。
 */

import { DiagnosticBag, type Diagnostic } from "scene-framework";
import { makeBaseYaw, placeAnchors, type AnchorPlacement } from "./anchors.js";
import { buildClusterGraph } from "./clusters.js";
import type { LayoutConfig, NormalizedContentProgram, NormalizedLayoutConfig } from "../config.js";
import { normalizeLayoutConfig, validateLayoutConfig } from "../config.js";
import { LayoutDiagnosticCode } from "../diagnostics.js";
import { collectAdjacency, doorsByRoom, neighborMapOf, selectDoors } from "../doors/relations.js";
import {
  configGridInfo,
  growFrom,
  pickEntryRect,
  pickRoomSize,
  rectCenter,
  requiredOverlapCells,
  roomWorld,
  toGridRect,
  type Direction,
} from "../geo/rooms.js";
import {
  contentDigestOf,
  structureDigest,
  type LayoutCluster,
  type LayoutDoor,
  type LayoutFloorInfo,
  type LayoutGridInfo,
  type LayoutGroup,
  type LayoutOpening,
  type LayoutPlan,
  type LayoutProp,
  type LayoutRoom,
  type LayoutStair,
  type LayoutWall,
  type LayoutZone,
} from "../plan.js";
import type { SampleBox } from "./sampling.js";
import { assignContentPrograms, programLabelsOf, type ProgramAssignment } from "../assignment/programs.js";
import { assignPurposes, type PurposeAssignment } from "../assignment/purposeAssign.js";
import { buildRegionIndex, selectContentRegions } from "./regions.js";
import { createLayoutStreams } from "../util/streams.js";
import { pickTemplate, placeScatterProps, placeTemplateProps } from "./template.js";
import { validateLayout } from "../validation/validate.js";
import { buildWalls } from "../doors/walls.js";
import { growCorridor, growFromAny, roomSizeFor, type RoomSeed } from "./grow.js";
import { gateAnchors, propFootprints, runAutoLayout } from "./autolayout.js";

const MAX_ATTEMPTS = 4;

export function generateLayout(input: LayoutConfig): LayoutPlan {
  const config = normalizeLayoutConfig(input);
  const grid = configGridInfo(config);
  const configBag = new DiagnosticBag();
  configBag.merge(validateLayoutConfig(config));
  if (configBag.hasErrors) return emptyPlan(config, grid, configBag.toArray());

  let best: LayoutPlan | null = null;
  for (let attempt = 0; attempt < MAX_ATTEMPTS; attempt++) {
    const plan = buildLayout(config, grid, attempt);
    if (!best || plan.rooms.length > best.rooms.length) best = plan;
    if (!needsRetry(plan)) return attempt === 0 ? plan : withRetryNote(plan, attempt);
  }
  return best as LayoutPlan;
}

/**
 * 什么情况该换一条派生流重试：**结构没长成形**，而不是"内容不理想"。
 *
 * 原来的触发条件只有主线被截断（PathShort）；单栋建筑模式下常见另一种失败——
 * 包络里只长出 1 个空间，入口独占，撤离无处可放（GroupShort / 缺入口 / 缺撤离）。
 * 这类失败与大参数改动无关，换一条派生流通常就好了，所以一并纳入重试。
 * 内容层诊断（模板没位置、涂装超预算）**不重试**：那是内容和配置的事，重试只会掩盖它。
 */
const RETRY_ON_ERROR = new Set<string>([
  LayoutDiagnosticCode.PathShort,
  LayoutDiagnosticCode.GroupShort,
  LayoutDiagnosticCode.MissingEntry,
  LayoutDiagnosticCode.MissingExit,
  LayoutDiagnosticCode.PlanEmpty,
  // 楼层长不出来 / 上下层没重叠（楼梯无处落）：换条流重长，别把"楼上没接上"当成成品。
  LayoutDiagnosticCode.LevelUnreachable,
]);

function needsRetry(plan: LayoutPlan): boolean {
  return plan.diagnostics.some((item) => item.severity === "error" && RETRY_ON_ERROR.has(item.code));
}

function buildLayout(config: NormalizedLayoutConfig, grid: LayoutGridInfo, attempt: number): LayoutPlan {
  const bag = new DiagnosticBag();
  const seed = attempt === 0 ? config.seed : `${String(config.seed)}#retry-${attempt}`;
  const streams = createLayoutStreams(seed);
  const minOverlap = requiredOverlapCells(grid.cell, config.doors.minWidth);

  // ── 围合组模式：房间按簇分开，带外壳与对外开口 ────────────
  if (config.groups) {
    const cluster = buildClusterGraph(config, grid, streams, minOverlap, bag);
    if (!cluster) return emptyPlan(config, grid, bag.toArray());
    bag.merge(cluster.diagnostics);
    return finishPlan(
      config,
      grid,
      streams,
      cluster.rooms,
      cluster.doors,
      cluster.walls,
      {
        groups: cluster.groups,
        openings: cluster.openings,
        zone: cluster.zone,
        programs: cluster.programs,
        floors: cluster.floors,
        stairs: cluster.stairs,
        clusters: cluster.clusters,
        buildings: cluster.clusters,
      },
      bag,
    );
  }

  const seeds: RoomSeed[] = [];

  // ── 主线：入口 + 逐间生长 ────────────────────────────────
  const entrySize = pickRoomSize(roomSizeFor(config, "entry"), streams.rooms);
  const entryRect = pickEntryRect(entrySize, grid, streams.rooms);
  seeds.push({ rect: entryRect, role: "entry", parentIndex: -1 });

  const mainTarget = streams.rooms.int(config.mainPath.min, config.mainPath.max);
  let prevIndex = 0;
  let prevDir: Direction | null = null;
  for (let index = 1; index < mainTarget; index++) {
    const size = pickRoomSize(roomSizeFor(config, "main"), streams.rooms);
    const grown = growFromAny(seeds, prevIndex, prevDir, size, grid, streams.rooms, 3, minOverlap);
    if (!grown) {
      const short = mainTarget - seeds.length;
      const belowMinimum = seeds.length < config.mainPath.min;
      const message = `主线只长出 ${seeds.length} 间，目标 ${mainTarget} 间（差 ${short} 间，网格或留白不足）`;
      if (belowMinimum) bag.error(LayoutDiagnosticCode.PathShort, message, { path: "mainPath" });
      else bag.warning(LayoutDiagnosticCode.PathShort, message, { path: "mainPath" });
      break;
    }
    seeds.push({ rect: grown.rect, role: "main", parentIndex: grown.parentIndex });
    prevIndex = seeds.length - 1;
    prevDir = grown.dir;
  }

  // ── 走廊：从任意已有房间拉出狭长通道，供后续支线继续生长 ──────
  const corridorCount = config.corridors ? streams.rooms.int(config.corridors.count.min, config.corridors.count.max) : 0;
  for (let corridor = 0; corridor < corridorCount; corridor++) {
    const grown = growCorridor(seeds, config.corridors!, grid, streams.rooms, minOverlap);
    if (!grown) {
      bag.info(LayoutDiagnosticCode.BranchShort, `走廊 ${corridor} 没有找到可放置的墙边，跳过`, {
        path: `corridors.${corridor}`,
      });
      break;
    }
    seeds.push({ rect: grown.rect, role: "corridor", parentIndex: grown.parentIndex });
  }

  // ── 支线：从已有房间再生长 ────────────────────────────────
  // 单个基点可能四面被围死；换 3 个基点各试一次，取“长得最多”的那次提交。
  const branchCount = config.branch.count.max > 0 ? streams.rooms.int(config.branch.count.min, config.branch.count.max) : 0;
  for (let branch = 0; branch < branchCount; branch++) {
    const targetRooms = streams.rooms.int(config.branch.rooms.min, config.branch.rooms.max);
    if (targetRooms === 0) continue;

    let bestAttempt: RoomSeed[] = [];
    for (let attempt = 0; attempt < 3; attempt++) {
      const baseIndex = streams.rooms.int(0, seeds.length - 1);
      let branchPrev = seeds[baseIndex].rect;
      let branchPrevIndex = baseIndex;
      let branchDir: Direction | null = null;
      const appended: RoomSeed[] = [];
      for (let index = 0; index < targetRooms; index++) {
        const size = pickRoomSize(roomSizeFor(config, "branch"), streams.rooms);
        const grown = growFrom(
          [...seeds.map((item) => item.rect), ...appended.map((item) => item.rect)],
          branchPrev,
          branchDir,
          size,
          grid,
          streams.rooms,
          3,
          minOverlap,
        );
        if (!grown) break;
        appended.push({ rect: grown.rect, role: "branch", parentIndex: branchPrevIndex });
        branchPrev = grown.rect;
        branchPrevIndex = seeds.length + appended.length - 1;
        branchDir = grown.dir;
      }
      if (appended.length > bestAttempt.length) bestAttempt = appended;
      if (bestAttempt.length === targetRooms) break;
    }

    for (const item of bestAttempt) seeds.push(item);
    if (bestAttempt.length < targetRooms) {
      const message = `支线 ${branch} 只长出 ${bestAttempt.length}/${targetRooms} 间（3 个基点都放不下）`;
      if (bestAttempt.length === 0) bag.warning(LayoutDiagnosticCode.BranchShort, message, { path: `branch.${branch}` });
      else bag.info(LayoutDiagnosticCode.BranchShort, message, { path: `branch.${branch}` });
    }
  }

  // ── 撤离：取离入口最远的实体房间（走廊只能当通路，不做撤离点） ───
  if (seeds.length >= 2) {
    let farIndex = -1;
    let farDistance = -1;
    const entryCenter = rectCenter(seeds[0].rect, grid.cell);
    for (let index = 1; index < seeds.length; index++) {
      if (seeds[index].role === "corridor") continue;
      const center = rectCenter(seeds[index].rect, grid.cell);
      const distance = (center.x - entryCenter.x) ** 2 + (center.z - entryCenter.z) ** 2;
      if (distance > farDistance) {
        farDistance = distance;
        farIndex = index;
      }
    }
    if (farIndex >= 0) seeds[farIndex] = { rect: seeds[farIndex].rect, role: "exit", parentIndex: seeds[farIndex].parentIndex };
  }

  // ── 房间对象 ─────────────────────────────────────────────
  const rooms: LayoutRoom[] = seeds.map((item, index) => {
    const world = roomWorld(item.rect, grid.cell);
    return {
      id: `room.${index}`,
      index,
      role: item.role,
      grid: toGridRect(item.rect),
      min: world.min,
      max: world.max,
      center: rectCenter(item.rect, grid.cell),
      doorIds: [],
      tags: [item.role],
    };
  });

  // ── 门与墙 ───────────────────────────────────────────────
  const rects = seeds.map((item) => item.rect);
  const candidates = collectAdjacency(rects);
  const selection = selectDoors(rects, candidates, grid.cell, config.doors, streams.doors);
  if (selection.skipped > 0) {
    bag.info(
      LayoutDiagnosticCode.DoorNarrow,
      `${selection.skipped} 个相邻房间对因共享墙长度不足 ${config.doors.minWidth}m 未开门`,
      { path: "doors" },
    );
  }
  const doors: readonly LayoutDoor[] = selection.doors;
  const doorIdsByRoom = doorsByRoom(doors);
  const roomsWithDoors: LayoutRoom[] = rooms.map((room) => ({
    ...room,
    doorIds: doorIdsByRoom.get(room.id) ?? [],
  }));
  const walls = buildWalls(roomsWithDoors, doors, config.wall);

  return finishPlan(config, grid, streams, roomsWithDoors, doors, walls, undefined, bag);
}

interface PlanParts {
  readonly groups: readonly LayoutGroup[];
  readonly openings: readonly LayoutOpening[];
  readonly zone: LayoutZone;
  /** clusters 里已经定好的房间→program；缺省（退化路径）时在 finishPlan 里现抽。 */
  readonly programs?: ProgramAssignment;
  /** clusters 里已经定好的房间→purpose；缺省（退化路径）时在 finishPlan 里现抽。 */
  readonly purposes?: PurposeAssignment;
  /** 楼层清单与层间楼梯；单层不传。 */
  readonly floors?: readonly LayoutFloorInfo[];
  readonly stairs?: readonly LayoutStair[];
  /** 空间区块一等实体；退化路径不传。 */
  readonly clusters?: readonly LayoutCluster[];
  /** @deprecated 兼容旧名：等同 `clusters`。 */
  readonly buildings?: readonly LayoutCluster[];
}

/** 内容与锚点：退化路径与簇群路径共用；parts 为空时摘要保持旧口径。 */
function finishPlan(
  config: NormalizedLayoutConfig,
  grid: LayoutGridInfo,
  streams: ReturnType<typeof createLayoutStreams>,
  rooms: readonly LayoutRoom[],
  doors: readonly LayoutDoor[],
  walls: readonly LayoutWall[],
  parts: PlanParts | undefined,
  bag: DiagnosticBag,
): LayoutPlan {
  // ── 内容：自动排布 / 模板 + 散件 ─────────────────────────
  //
  // ── 内容程序：每间房一个 program（`contentPrograms` 未配置时这一步是恒等） ──
  //
  // 一间房一条派生子路径（`content/program/<roomId>`），所以换 program 只影响那一间的内容
  // 预算与密度，不挪结构、不挪别房间的点位。
  // 簇群路径上 program 早在 clusters 里就定了（开口宽度要用），这里直接复用，
  // 不重抽一次——重抽虽然结果相同（路径是 `content/program/<roomId>`），但会白算一遍。
  const programAssign = parts?.programs ?? assignContentPrograms(rooms, config.contentPrograms, streams.random);
  const workRooms: readonly LayoutRoom[] = programAssign.rooms;

  // ── 用途身份：与 program 同一条派生流、同一批房间；未配 purposes 时恒等 ──
  const purposeAssign =
    parts?.purposes ?? assignPurposes(workRooms, config.purposes, streams.random, neighborMapOf(doors));
  const purposeRooms: readonly LayoutRoom[] = purposeAssign.rooms;

  // ── 内容区域：从"体积/方块"看场景，而不是从"房间列表"看 ─────────────
  //
  // 这里不再写 `level === 0`。区域索引把房间、楼梯井、层高一起铺成"每层每格是什么方块"，
  // 内容侧只挑区域、按区域倍率放东西——单层与多层共用一条路径，
  // 楼上要变稀疏只需要 `config.contentRegions` 里给几条规则。
  const regionIndex = buildRegionIndex({
    rooms: workRooms,
    walls,
    doors,
    stairs: parts?.stairs,
    floors: parts?.floors,
    cell: grid.cell,
  });
  const programIdOf = (roomId: string): string | undefined =>
    (programAssign.byRoom.get(roomId) as NormalizedContentProgram | undefined)?.id;
  const contentSelection = selectContentRegions(regionIndex, config.contentRegions, programIdOf);
  const contentRooms: readonly LayoutRoom[] = purposeRooms.filter((room) =>
    contentSelection.regions.some((region) => region.roomId === room.id),
  );
  // 楼梯井/电梯井这类"区域内占位块"同时是内容禁区：锚点采样与自动排布都要避开，
  // 否则会摆出"货架骑在踏步上""刷怪点卡在梯井里"。
  const stairBoxes: SampleBox[] = contentSelection.regions.flatMap((region) => region.blockers);

  // 自动排布先定锚点（内容是语义，先占位），再让物件避让锚点；
  // 模板路径保持历史顺序（先物件，锚点再避开物件）。
  const autoSpec = config.autoLayout?.enabled ? config.autoLayout : null;
  const useAuto = Boolean(autoSpec && config.assets.length > 0);
  const autoPlacement =
    autoSpec && useAuto
      ? runAutoLayout(
          contentRooms,
          doors,
          config,
          autoSpec,
          streams,
          parts?.openings ?? [],
          programAssign.byRoom,
          contentSelection.propScaleById,
          contentSelection.anchorScaleById,
          stairBoxes,
          purposeAssign.byRoom,
        )
      : null;

  let finalRooms: LayoutRoom[] = [...purposeRooms];
  let props: readonly LayoutProp[] = autoPlacement?.props ?? [];

  if (!useAuto) {
    const templateByRoom = new Map<string, NonNullable<ReturnType<typeof pickTemplate>>>();
    for (const room of contentRooms) {
      const template = pickTemplate(config.templates, room.role, room.grid, streams.templates);
      if (template) templateByRoom.set(room.id, template);
    }
    finalRooms = workRooms.map((room) => {
      const template = templateByRoom.get(room.id);
      return template ? { ...room, templateId: template.id } : room;
    });

    const collected: LayoutProp[] = [];
    for (const room of contentRooms) {
      const template = templateByRoom.get(room.id);
      if (!template) continue;
      const placed = placeTemplateProps(room, template, doors, streams.decor);
      collected.push(...placed.props);
      bag.merge(placed.diagnostics);
    }
    const scatter = placeScatterProps(contentRooms, config.decor, doors, streams.decor);
    collected.push(...scatter.props);
    bag.merge(scatter.diagnostics);
    props = collected;
  }

  // ── 锚点 ─────────────────────────────────────────────────
  let anchorPlacement: AnchorPlacement;
  if (autoPlacement) {
    anchorPlacement = { anchors: autoPlacement.anchors, diagnostics: autoPlacement.diagnostics };
  } else {
    anchorPlacement = placeAnchors(
      contentRooms,
      doors,
      config,
      { loot: streams.loot, spawn: streams.spawn },
      makeBaseYaw(contentRooms, doors),
      [...propFootprints(props), ...stairBoxes],
      programAssign.byRoom,
      contentSelection.anchorScaleById,
    );
  }
  bag.merge(anchorPlacement.diagnostics);

  // 入口/撤离落在门外场院（`zone.anchors: "gates"`）：建筑是目标，不是出生点。
  // 两道门之间隔着整片场区与建筑，撤离距离由场地宽度决定，而不是建筑宽度。
  if (parts && config.zone?.anchors === "gates") {
    anchorPlacement = {
      anchors: gateAnchors(anchorPlacement.anchors, parts.zone, finalRooms, config.zone?.siteDepth ?? 4),
      diagnostics: anchorPlacement.diagnostics,
    };
  }

  const digest = structureDigest(finalRooms, doors, walls, parts);
  const contentDigest = contentDigestOf(props, anchorPlacement.anchors);
  // 程序标签随计划一起走：`SceneDecl` 从 `plan.programs` 取语义，不必再让产品把表传第二遍。
  const programs = programLabelsOf(config.contentPrograms, programAssign.byRoom);
  // 用途身份表：roomId → purposeId；未分配用途时缺省，保持旧计划形状。
  const purposeLabels: Record<string, string> | undefined =
    purposeAssign.byRoom.size > 0
      ? Object.fromEntries([...purposeAssign.byRoom].map(([roomId, purpose]) => [roomId, purpose.id]))
      : undefined;
  const provisional: LayoutPlan = {
    seed: String(config.seed),
    digest,
    contentDigest,
    config,
    grid,
    rooms: finalRooms,
    doors,
    walls,
    props,
    anchors: anchorPlacement.anchors,
    diagnostics: bag.toArray(),
    ...(parts ? { groups: parts.groups, openings: parts.openings, zone: parts.zone } : {}),
    ...(parts?.clusters && parts.clusters.length > 0
      ? { clusters: parts.clusters, buildings: parts.clusters }
      : {}),
    ...(parts?.floors && parts.floors.length > 1 ? { floors: parts.floors } : {}),
    ...(parts?.stairs && parts.stairs.length > 0 ? { stairs: parts.stairs } : {}),
    ...(programs ? { programs } : {}),
    ...(purposeLabels ? { purposes: purposeLabels } : {}),
  };

  const validation = validateLayout(provisional);
  return { ...provisional, diagnostics: [...provisional.diagnostics, ...validation] };
}

function withRetryNote(plan: LayoutPlan, attempt: number): LayoutPlan {
  const note: Diagnostic = {
    severity: "info",
    code: LayoutDiagnosticCode.Retried,
    message: `前 ${attempt} 次派生流的结构不合格（房间图或围合组未长成形），采用第 ${attempt + 1} 次`,
    path: "seed",
  };
  return { ...plan, diagnostics: [note, ...plan.diagnostics] };
}

/** 配置错误时的空计划：仍然带 digest，便于工具链断定为”未生成”而不是”生成失败”。 */
function emptyPlan(config: NormalizedLayoutConfig, grid: LayoutGridInfo, diagnostics: readonly Diagnostic[]): LayoutPlan {
  return {
    seed: String(config.seed),
    digest: structureDigest([], [], []),
    contentDigest: contentDigestOf([], []),
    config,
    grid,
    rooms: [],
    doors: [],
    walls: [],
    props: [],
    anchors: [],
    diagnostics,
  };
}

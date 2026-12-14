/**
 * 生成入口：配置 → 房间图 → 门 → 墙 → 模板/散件 → 锚点 → 计划。
 *
 * 两阶段（先图后几何）保持不变：房间图只决定格矩形与门，墙段与物件都由图推导。
 * 生长是随机的，可能因为“上一间正好被围死”提前截断；此时换一条派生流重试，
 * 最多 4 次，取满足主线长度的第一次。重试只依赖 seed 与配置，因此仍然可复现。
 *
 * 分层：网格生长见 `grow.ts`，自动排布/锚点/占地禁区见 `autolayout.ts`，
 * 内容/锚点收尾链见 `finishPlan.ts`；本文件只负责编排入口、生长流程与计划兜底。
 */

import { DiagnosticBag, type Diagnostic } from "scene-framework";
import { buildClusterGraph } from "./clusters.js";
import type { LayoutConfig, NormalizedLayoutConfig } from "../config.js";
import { normalizeLayoutConfig, validateLayoutConfig } from "../config.js";
import { LayoutDiagnosticCode } from "../diagnostics.js";
import { collectAdjacency, doorsByRoom, selectDoors } from "../doors/relations.js";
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
  type LayoutDoor,
  type LayoutGridInfo,
  type LayoutPlan,
  type LayoutRoom,
} from "../plan.js";
import { runWithRetry } from "../engine/index.js";
import { createLayoutStreams } from "../util/streams.js";
import { finishPlan } from "./finishPlan.js";
import { buildWalls } from "../doors/walls.js";
import { growCorridor, growFromAny, roomSizeFor, type RoomSeed } from "./grow.js";

const MAX_ATTEMPTS = 4;

export function generateLayout(input: LayoutConfig): LayoutPlan {
  const config = normalizeLayoutConfig(input);
  const grid = configGridInfo(config);
  const configBag = new DiagnosticBag();
  configBag.merge(validateLayoutConfig(config));
  if (configBag.hasErrors) return emptyPlan(config, grid, configBag.toArray());

  return runWithRetry<LayoutPlan>({
    produce: (attempt) => buildLayout(config, grid, attempt),
    policy: {
      maxAttempts: MAX_ATTEMPTS,
      retryable: (plan) => needsRetry(plan),
      isBetter: (current, incumbent) => current.rooms.length > incumbent.rooms.length,
      note: (plan, attempt) => withRetryNote(plan, attempt),
    },
  });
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

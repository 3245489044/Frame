/**
 * 生成入口：配置 → 房间图 → 门 → 墙 → 模板/散件 → 锚点 → 计划。
 *
 * 两阶段（先图后几何）保持不变：房间图只决定格矩形与门，墙段与物件都由图推导。
 * 生长是随机的，可能因为“上一间正好被围死”提前截断；此时换一条派生流重试，
 * 最多 4 次，取满足主线长度的第一次。重试只依赖 seed 与配置，因此仍然可复现。
 */

import { DiagnosticBag, type Diagnostic } from "scene-framework";

import { makeBaseYaw, placeAnchors } from "./anchors.js";
import type { LayoutConfig, NormalizedLayoutConfig } from "./config.js";
import { normalizeLayoutConfig, validateLayoutConfig } from "./config.js";
import { LayoutDiagnosticCode } from "./diagnostics.js";
import { collectAdjacency, selectDoors } from "./doors.js";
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
  type Rect,
} from "./rooms.js";
import {
  contentDigestOf,
  structureDigest,
  type LayoutDoor,
  type LayoutGridInfo,
  type LayoutPlan,
  type LayoutProp,
  type LayoutRoom,
} from "./plan.js";
import { createLayoutStreams } from "./streams.js";
import { pickTemplate, placeScatterProps, placeTemplateProps } from "./template.js";
import { validateLayout } from "./validate.js";
import { buildWalls } from "./walls.js";

interface RoomSeed {
  readonly rect: Rect;
  readonly role: LayoutRoom["role"];
}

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
    const truncated = plan.diagnostics.some((item) => item.code === LayoutDiagnosticCode.PathShort);
    if (!truncated) return attempt === 0 ? plan : withRetryNote(plan, attempt);
  }
  return best as LayoutPlan;
}

function buildLayout(config: NormalizedLayoutConfig, grid: LayoutGridInfo, attempt: number): LayoutPlan {
  const bag = new DiagnosticBag();
  const seed = attempt === 0 ? config.seed : `${String(config.seed)}#retry-${attempt}`;
  const streams = createLayoutStreams(seed);
  const minOverlap = requiredOverlapCells(grid.cell, config.doors.minWidth);
  const seeds: RoomSeed[] = [];

  // ── 主线：入口 + 逐间生长 ────────────────────────────────
  const entrySize = pickRoomSize(config.room, streams.layout);
  const entryRect = pickEntryRect(entrySize, grid, streams.layout);
  seeds.push({ rect: entryRect, role: "entry" });

  const mainTarget = streams.layout.int(config.mainPath.min, config.mainPath.max);
  let prev = entryRect;
  let prevDir: Direction | null = null;
  for (let index = 1; index < mainTarget; index++) {
    const size = pickRoomSize(config.room, streams.layout);
    const grown = growFrom(seeds.map((item) => item.rect), prev, prevDir, size, grid, streams.layout, 3, minOverlap);
    if (!grown) {
      const short = mainTarget - seeds.length;
      const belowMinimum = seeds.length < config.mainPath.min;
      const message = `主线只长出 ${seeds.length} 间，目标 ${mainTarget} 间（差 ${short} 间，网格或留白不足）`;
      if (belowMinimum) bag.error(LayoutDiagnosticCode.PathShort, message, { path: "mainPath" });
      else bag.warning(LayoutDiagnosticCode.PathShort, message, { path: "mainPath" });
      break;
    }
    seeds.push({ rect: grown.rect, role: "main" });
    prev = grown.rect;
    prevDir = grown.dir;
  }
  if (seeds.length >= 2) seeds[seeds.length - 1] = { rect: seeds[seeds.length - 1].rect, role: "exit" };

  // ── 支线：从已有房间再生长 ────────────────────────────────
  // 单个基点可能四面被围死；换 3 个基点各试一次，取“长得最多”的那次提交。
  const branchCount = config.branch.count.max > 0 ? streams.layout.int(config.branch.count.min, config.branch.count.max) : 0;
  for (let branch = 0; branch < branchCount; branch++) {
    const targetRooms = streams.layout.int(config.branch.rooms.min, config.branch.rooms.max);
    if (targetRooms === 0) continue;

    let bestAttempt: RoomSeed[] = [];
    for (let attempt = 0; attempt < 3; attempt++) {
      const baseIndex = streams.layout.int(0, seeds.length - 1);
      let branchPrev = seeds[baseIndex].rect;
      let branchDir: Direction | null = null;
      const appended: RoomSeed[] = [];
      for (let index = 0; index < targetRooms; index++) {
        const size = pickRoomSize(config.room, streams.layout);
        const grown = growFrom(
          [...seeds.map((item) => item.rect), ...appended.map((item) => item.rect)],
          branchPrev,
          branchDir,
          size,
          grid,
          streams.layout,
          3,
          minOverlap,
        );
        if (!grown) break;
        appended.push({ rect: grown.rect, role: "branch" });
        branchPrev = grown.rect;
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
  const selection = selectDoors(rects, candidates, grid.cell, config.doors, streams.layout);
  if (selection.skipped > 0) {
    bag.info(
      LayoutDiagnosticCode.DoorNarrow,
      `${selection.skipped} 个相邻房间对因共享墙长度不足 ${config.doors.minWidth}m 未开门`,
      { path: "doors" },
    );
  }
  const doors: readonly LayoutDoor[] = selection.doors;
  const doorsByRoom = new Map<string, string[]>();
  for (const door of doors) {
    for (const roomId of [door.a, door.b]) {
      const list = doorsByRoom.get(roomId) ?? [];
      list.push(door.id);
      doorsByRoom.set(roomId, list);
    }
  }
  const roomsWithDoors: LayoutRoom[] = rooms.map((room) => ({
    ...room,
    doorIds: doorsByRoom.get(room.id) ?? [],
  }));
  const walls = buildWalls(roomsWithDoors, doors, config.wall);

  // ── 模板与散件 ───────────────────────────────────────────
  const templateByRoom = new Map<string, NonNullable<ReturnType<typeof pickTemplate>>>();
  for (const room of roomsWithDoors) {
    const template = pickTemplate(config.templates, room.role, room.grid, streams.layout);
    if (template) templateByRoom.set(room.id, template);
  }
  const roomsWithTemplates: LayoutRoom[] = roomsWithDoors.map((room) => {
    const template = templateByRoom.get(room.id);
    return template ? { ...room, templateId: template.id } : room;
  });

  const props: LayoutProp[] = [];
  for (const room of roomsWithTemplates) {
    const template = templateByRoom.get(room.id);
    if (!template) continue;
    const placed = placeTemplateProps(room, template, doors, streams.decor);
    props.push(...placed.props);
    bag.merge(placed.diagnostics);
  }
  const scatter = placeScatterProps(roomsWithTemplates, config.decor, doors, streams.decor);
  props.push(...scatter.props);
  bag.merge(scatter.diagnostics);

  // ── 锚点 ─────────────────────────────────────────────────
  const anchorPlacement = placeAnchors(
    roomsWithTemplates,
    doors,
    config,
    { loot: streams.loot, spawn: streams.spawn },
    makeBaseYaw(roomsWithTemplates),
  );
  bag.merge(anchorPlacement.diagnostics);

  const digest = structureDigest(roomsWithTemplates, doors, walls);
  const contentDigest = contentDigestOf(props, anchorPlacement.anchors);
  const provisional: LayoutPlan = {
    seed: String(config.seed),
    digest,
    contentDigest,
    config,
    grid,
    rooms: roomsWithTemplates,
    doors,
    walls,
    props,
    anchors: anchorPlacement.anchors,
    diagnostics: bag.toArray(),
  };

  const validation = validateLayout(provisional);
  return { ...provisional, diagnostics: [...provisional.diagnostics, ...validation] };
}

function withRetryNote(plan: LayoutPlan, attempt: number): LayoutPlan {
  const note: Diagnostic = {
    severity: "info",
    code: LayoutDiagnosticCode.Retried,
    message: `原始 seed 的前 ${attempt} 次生长被截断，采用第 ${attempt + 1} 次派生流的结果`,
    path: "seed",
  };
  return { ...plan, diagnostics: [note, ...plan.diagnostics] };
}

/** 配置错误时的空计划：仍然带 digest，便于工具链断定为“未生成”而不是“生成失败”。 */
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

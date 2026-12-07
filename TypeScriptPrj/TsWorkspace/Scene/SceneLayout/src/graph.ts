/**
 * 生成入口：配置 → 房间图 → 门 → 墙 → 模板/散件 → 锚点 → 计划。
 *
 * 两阶段（先图后几何）保持不变：房间图只决定格矩形与门，墙段与物件都由图推导。
 * 生长是随机的，可能因为“上一间正好被围死”提前截断；此时换一条派生流重试，
 * 最多 4 次，取满足主线长度的第一次。重试只依赖 seed 与配置，因此仍然可复现。
 */

import { DiagnosticBag, type Diagnostic, type Rng } from "scene-framework";

import { makeBaseYaw, placeAnchors } from "./anchors.js";
import type { LayoutConfig, NormalizedLayoutConfig } from "./config.js";
import { normalizeLayoutConfig, validateLayoutConfig } from "./config.js";
import { LayoutDiagnosticCode } from "./diagnostics.js";
import { collectAdjacency, selectDoors } from "./doors.js";
import {
  candidateRect,
  configGridInfo,
  directionOrder,
  growFrom,
  insideGrid,
  intersects,
  pickEntryRect,
  pickRoomSize,
  rectCenter,
  requiredOverlapCells,
  roomWorld,
  shiftRange,
  toGridRect,
  type Direction,
  type Growth,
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
  /** 挂在哪个已有房间上；入口为 -1。 */
  readonly parentIndex: number;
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
  const entrySize = pickRoomSize(roomSizeFor(config, "entry"), streams.layout);
  const entryRect = pickEntryRect(entrySize, grid, streams.layout);
  seeds.push({ rect: entryRect, role: "entry", parentIndex: -1 });

  const mainTarget = streams.layout.int(config.mainPath.min, config.mainPath.max);
  let prevIndex = 0;
  let prevDir: Direction | null = null;
  for (let index = 1; index < mainTarget; index++) {
    const size = pickRoomSize(roomSizeFor(config, "main"), streams.layout);
    const grown = growFromAny(seeds, prevIndex, prevDir, size, grid, streams.layout, 3, minOverlap);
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
  const corridorCount = config.corridors ? streams.layout.int(config.corridors.count.min, config.corridors.count.max) : 0;
  for (let corridor = 0; corridor < corridorCount; corridor++) {
    const grown = growCorridor(seeds, config.corridors!, grid, streams.layout, minOverlap);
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
  const branchCount = config.branch.count.max > 0 ? streams.layout.int(config.branch.count.min, config.branch.count.max) : 0;
  for (let branch = 0; branch < branchCount; branch++) {
    const targetRooms = streams.layout.int(config.branch.rooms.min, config.branch.rooms.max);
    if (targetRooms === 0) continue;

    let bestAttempt: RoomSeed[] = [];
    for (let attempt = 0; attempt < 3; attempt++) {
      const baseIndex = streams.layout.int(0, seeds.length - 1);
      let branchPrev = seeds[baseIndex].rect;
      let branchPrevIndex = baseIndex;
      let branchDir: Direction | null = null;
      const appended: RoomSeed[] = [];
      for (let index = 0; index < targetRooms; index++) {
        const size = pickRoomSize(roomSizeFor(config, "branch"), streams.layout);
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
    makeBaseYaw(roomsWithTemplates, doors),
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

function roomSizeFor(config: NormalizedLayoutConfig, role: LayoutRoom["role"]) {
  return config.roomByRole[role] ?? config.room;
}

interface AnyGrowth extends Growth {
  readonly parentIndex: number;
}

/**
 * 从任意已有房间生长：优先接上一次生长的房间，再试少量随机房间，最后兜底遍历全部。
 * 大网格里只沿“上一间”生长会退化成一条蛇，这条路径让主干摊开成簇。
 */
function growFromAny(
  seeds: readonly RoomSeed[],
  prevIndex: number,
  lastDir: Direction | null,
  size: { w: number; d: number },
  grid: LayoutGridInfo,
  rng: Rng,
  attemptsPerDir: number,
  minOverlap: number,
): AnyGrowth | null {
  const rects = seeds.map((item) => item.rect);
  const childCount = new Map<number, number>();
  for (const item of seeds) {
    if (item.parentIndex >= 0) childCount.set(item.parentIndex, (childCount.get(item.parentIndex) ?? 0) + 1);
  }
  const leaves = seeds
    .map((_, index) => index)
    .filter((index) => (childCount.get(index) ?? 0) === 0);
  const pool = leaves.length > 0 ? leaves : seeds.map((_, index) => index);
  const candidates: number[] = [prevIndex];
  for (let index = 0; index < 3; index++) {
    const picked = pool[rng.int(0, pool.length - 1)];
    if (!candidates.includes(picked)) candidates.push(picked);
  }
  const tryParents = (parents: readonly number[]): AnyGrowth | null => {
    for (const parentIndex of parents) {
      const grown = growFrom(
        rects,
        rects[parentIndex],
        parentIndex === prevIndex ? lastDir : null,
        size,
        grid,
        rng,
        attemptsPerDir,
        minOverlap,
      );
      if (grown) return { ...grown, parentIndex };
    }
    return null;
  };

  const direct = tryParents(candidates);
  if (direct) return direct;
  const rest = shuffle(allIndexes(seeds.length), rng).filter((index) => !candidates.includes(index));
  return tryParents(rest);
}

/** 走廊：先定宽度与长度，再沿某个方向贴到已有房间的墙上；方向决定长边朝向。 */
function growCorridor(
  seeds: readonly RoomSeed[],
  spec: NonNullable<NormalizedLayoutConfig["corridors"]>,
  grid: LayoutGridInfo,
  rng: Rng,
  minOverlap: number,
): AnyGrowth | null {
  const width = rng.int(spec.width.min, spec.width.max);
  const length = rng.int(spec.length.min, spec.length.max);
  const rects = seeds.map((item) => item.rect);
  const parents = shuffle(allIndexes(seeds.length), rng);
  for (const parentIndex of parents) {
    for (const dir of directionOrder(null, rng)) {
      const size = dir === "east" || dir === "west" ? { w: length, d: width } : { w: width, d: length };
      const [shiftMin, shiftMax] = shiftRange(rects[parentIndex], dir, size, minOverlap);
      const fits = (shift: number): boolean => {
        const rect = candidateRect(rects[parentIndex], dir, size, shift);
        return insideGrid(rect, grid) && !rects.some((room) => intersects(room, rect));
      };
      if (fits(0)) return { rect: candidateRect(rects[parentIndex], dir, size, 0), dir, parentIndex };
      for (let attempt = 0; attempt < 5; attempt++) {
        const shift = rng.int(shiftMin, shiftMax);
        if (shift !== 0 && fits(shift)) {
          return { rect: candidateRect(rects[parentIndex], dir, size, shift), dir, parentIndex };
        }
      }
      for (let shift = shiftMin; shift <= shiftMax; shift++) {
        if (shift !== 0 && fits(shift)) {
          return { rect: candidateRect(rects[parentIndex], dir, size, shift), dir, parentIndex };
        }
      }
    }
  }
  return null;
}

function allIndexes(count: number): number[] {
  return Array.from({ length: count }, (_, index) => index);
}

function shuffle(values: readonly number[], rng: Rng): number[] {
  const result = [...values];
  for (let index = result.length - 1; index > 0; index--) {
    const other = rng.int(0, index);
    [result[index], result[other]] = [result[other], result[index]];
  }
  return result;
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

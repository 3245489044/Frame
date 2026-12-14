/**
 * 区域原语（region primitive）：把生成结果看成**按格（block）堆起来的体积**，
 * 而不是"一堆房间矩形"。
 *
 * 为什么要这层：内容排布（道具、搜刮/刷怪锚点）原先只认 `room`，并且直接在
 * `graph.ts` 里写死"只排首层"。楼一旦有多层，这种写法立刻失效——要么楼上永远空，
 * 要么把楼上物件按地面高度摆出来（穿模/浮空）。正确做法是内容侧看不到"房间列表"，
 * 只看到"某一层某一格是什么方块、能不能站人"，于是：
 *
 * - 单层、多层使用同一条路径；
 * - 地上能站的地方自动就是可排布区域，楼梯井/墙体自然被排除；
 * - 想加"走廊/屋顶/地窖"这类新区域，只需让体积多出一种方块种类，排布逻辑不用改。
 *
 * 这一层是**纯数据**（零 THREE、零场景依赖），只从 `LayoutPlan` 派生。
 */

import type { LayoutDoor, LayoutFloorInfo, LayoutRoom, LayoutStair, LayoutWall } from "../plan.js";
import type { LayoutRole } from "../config.js";

/** 一个格子里的方块种类。`air` 可站人，其余都占位。 */
export type RegionBlock = "air" | "stair" | "solid" | "outside";

/** 世界坐标下的竖直范围（米）。 */
export interface RegionBand {
  readonly baseY: number;
  readonly topY: number;
}

/** 世界矩形（米），与 `roofPlan` 的矩形同口径。 */
export interface RegionRect {
  readonly minX: number;
  readonly maxX: number;
  readonly minZ: number;
  readonly maxZ: number;
}

/**
 * 一个可排布区域：一层的**一组房间并集**。房间是最小单元（`roomId` 与之 1:1），
 * 但排布侧只消费 `cells` / `blockers` / `band`，不关心房间是矩形还是 L 形。
 */
export interface LayoutRegion {
  readonly id: string;
  readonly roomId: string;
  readonly level: number;
  readonly band: RegionBand;
  readonly area: number;
  readonly tags: readonly string[];
  readonly role: LayoutRole;
  /** 该区域占用的格坐标（世界格心）。 */
  readonly cells: readonly { readonly x: number; readonly z: number }[];
  /** 区域内不可用的块（楼梯井、电梯井等），采样要避开。 */
  readonly blockers: readonly RegionRect[];
}

export interface RegionCellQuery {
  readonly cell: number;
  readonly levels: readonly LayoutFloorInfo[];
  readonly regions: readonly LayoutRegion[];
  /** 某一层某格是什么方块。 */
  blockAt(level: number, x: number, z: number): RegionBlock;
  /** 某格的地面标高；`air`/`stair` 都返回所在层楼面，`outside/solid` 返回 null。 */
  floorAt(level: number, x: number, z: number): number | null;
  /** 命中某点的区域。 */
  regionAt(level: number, x: number, z: number): LayoutRegion | null;
}

export interface RegionIndexInput {
  readonly rooms: readonly LayoutRoom[];
  readonly walls: readonly LayoutWall[];
  readonly doors: readonly LayoutDoor[];
  readonly stairs?: readonly LayoutStair[];
  readonly floors?: readonly LayoutFloorInfo[];
  readonly cell: number;
}

/** 默认层高：没有 `floors` 时按"单层 = 一栋"，用墙高封顶。 */
const DEFAULT_FLOOR_HEIGHT = 3;

/**
 * 从计划派生体积索引。
 *
 * 口径（刻意保守）：
 * - 房间矩形内部的格 = `air`；楼梯井覆盖的格 = `stair`（不能摆货、不能刷怪）。
 * - 墙只出现在格边界，不占格；所以"贴墙摆放"仍可用 `blockers` 之外的整格。
 * - 层高取 `floors[level].height`，单层时取所有房间的 `baseY=0`、层高按首层。
 */
export function buildRegionIndex(input: RegionIndexInput): RegionCellQuery {
  const { rooms, stairs = [], floors = [], cell } = input;
  const levels: LayoutFloorInfo[] =
    floors.length > 0
      ? [...floors]
      : [{ level: 0, baseY: 0, height: DEFAULT_FLOOR_HEIGHT }];
  const heightOf = new Map<number, number>();
  for (const floor of levels) heightOf.set(floor.level, floor.height);
  for (const room of rooms) {
    const level = room.level ?? 0;
    if (!heightOf.has(level)) heightOf.set(level, DEFAULT_FLOOR_HEIGHT);
  }

  const regions: LayoutRegion[] = [];
  const byRoom = new Map<string, LayoutRegion>();
  for (const room of rooms) {
    const level = room.level ?? 0;
    const baseY = room.baseY ?? levels.find((floor) => floor.level === level)?.baseY ?? 0;
    const topY = baseY + (heightOf.get(level) ?? DEFAULT_FLOOR_HEIGHT);
    const cells: { x: number; z: number }[] = [];
    for (let gx = room.grid.x; gx < room.grid.x + room.grid.w; gx++) {
      for (let gz = room.grid.z; gz < room.grid.z + room.grid.d; gz++) {
        cells.push({ x: (gx + 0.5) * cell, z: (gz + 0.5) * cell });
      }
    }
    const blockers = stairs
      .filter((stair) => stair.fromLevel === level)
      .map((stair) => stair.rect)
      .filter((rect) => overlapsGrid(rect, room))
      .map((rect) => ({ minX: rect.min.x, maxX: rect.max.x, minZ: rect.min.z, maxZ: rect.max.z }));
    const region: LayoutRegion = {
      id: `region.${room.id}`,
      roomId: room.id,
      level,
      band: { baseY, topY },
      area: room.area ?? room.grid.w * room.grid.d * cell * cell,
      tags: room.tags,
      role: room.role,
      cells,
      blockers,
    };
    regions.push(region);
    byRoom.set(room.id, region);
  }

  const stairRects = stairs.map((stair) => ({ level: stair.fromLevel, rect: stair.rect }));
  const blockAt = (level: number, x: number, z: number): RegionBlock => {
    const stair = stairRects.find(
      ({ level: stairLevel, rect }) =>
        stairLevel === level && x >= rect.min.x && x <= rect.max.x && z >= rect.min.z && z <= rect.max.z,
    );
    if (stair) return "stair";
    const room = roomAt(level, x, z);
    return room ? "air" : "outside";
  };
  const roomAt = (level: number, x: number, z: number): LayoutRoom | undefined =>
    rooms.find((room) => {
      if ((room.level ?? 0) !== level) return false;
      return x >= room.min.x && x <= room.max.x && z >= room.min.z && z <= room.max.z;
    });
  const floorAt = (level: number, x: number, z: number): number | null => {
    const room = roomAt(level, x, z);
    if (!room) return null;
    return room.baseY ?? levels.find((floor) => floor.level === level)?.baseY ?? 0;
  };

  return {
    cell,
    levels,
    regions,
    blockAt,
    floorAt,
    regionAt(level, x, z) {
      const room = roomAt(level, x, z);
      return room ? byRoom.get(room.id) ?? null : null;
    },
  };
}

function overlapsGrid(rect: { min: { x: number; z: number }; max: { x: number; z: number } }, room: LayoutRoom): boolean {
  return rect.min.x < room.max.x && rect.max.x > room.min.x && rect.min.z < room.max.z && rect.max.z > room.min.z;
}

/**
 * 内容区域规则：**通用**的"哪里放什么"，而不是在代码里按楼层写死。
 *
 * 规则按声明顺序匹配，一条区域只被第一条命中的规则接管（后面的规则只作用于剩余区域），
 * 于是"上层稀疏、机房更空、入口房只放货"这类策略都可以用数据表达。
 */
export interface ContentRegionRuleSpec {
  readonly id: string;
  /** `"all"` 或缺省 = 所有层。 */
  readonly levels?: "all" | readonly number[];
  readonly roles?: readonly LayoutRole[];
  readonly programs?: readonly string[];
  readonly tags?: readonly string[];
  readonly minArea?: number;
  /** 锚点配额倍率（乘在 room program / 全局 perRoom 上）。 */
  readonly anchorScale?: number;
  /** 道具密度倍率（乘在 program / 全局密度上）。 */
  readonly propScale?: number;
}

export interface ContentRegionSelection {
  /** 参与内容排布的区域（房间）。 */
  readonly regions: readonly LayoutRegion[];
  /** 逐房间锚点倍率；缺省 1。 */
  readonly anchorScaleById: ReadonlyMap<string, number>;
  /** 逐房间道具密度倍率；缺省 1。 */
  readonly propScaleById: ReadonlyMap<string, number>;
}

/**
 * 选中内容区域。
 *
 * 缺省（没有规则）等价于"全部区域、倍率 1"——单层配置逐位不变；
 * 多层时天然让每层都能排内容，不需要在调用方写 `level === 0`。
 */
export function selectContentRegions(
  index: RegionCellQuery,
  rules: readonly ContentRegionRuleSpec[] = [],
  programIdOf: (roomId: string) => string | undefined = () => undefined,
): ContentRegionSelection {
  const anchorScaleById = new Map<string, number>();
  const propScaleById = new Map<string, number>();

  for (const region of index.regions) {
    // 一个区域只被**第一条**命中的规则接管：规则顺序就是优先级，
    // 后面的规则只影响没被前面接管的区域。
    const rule = rules.find((candidate) => matches(candidate, region, programIdOf));
    anchorScaleById.set(region.roomId, rule?.anchorScale ?? 1);
    propScaleById.set(region.roomId, rule?.propScale ?? 1);
  }

  return { regions: index.regions, anchorScaleById, propScaleById };
}

function matches(rule: ContentRegionRuleSpec, region: LayoutRegion, programIdOf: (roomId: string) => string | undefined): boolean {
  if (rule.levels && rule.levels !== "all" && !rule.levels.includes(region.level)) return false;
  if (rule.roles && !rule.roles.includes(region.role)) return false;
  if (rule.tags && !rule.tags.some((tag) => region.tags.includes(tag))) return false;
  if (rule.minArea !== undefined && region.area < rule.minArea) return false;
  if (rule.programs && rule.programs.length > 0) {
    const program = programIdOf(region.roomId);
    if (!program || !rule.programs.includes(program)) return false;
  }
  return true;
}

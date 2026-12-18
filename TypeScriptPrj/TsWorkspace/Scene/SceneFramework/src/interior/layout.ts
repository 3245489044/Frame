/**
 * 摆放几何语式（furnish layout）：把"一组家具怎么排"从摆放流程里提出来。
 *
 * 为什么要有这一层：`furnitureSets.ts` 已经给了组语式（工位簇 / 货架排 / 储物柜排…），
 * 但摆放侧只把它当成"候选件池"——三件家具各在自己身上随机取位，摆出来是三个孤岛，
 * 读不出"排""簇""对"这些关系。组语式的价值全在**相对位置**上，所以几何必须单独成层：
 *
 * - 这一层只管**纯几何 + 一个"能不能放"的判定函数**（`FreeCheck`），不认门、不认地毯、
 *   不认预算——那些是策略，留在 `interior.ts`；两边因此不会各算一遍容差。
 * - 只有四种读法：`wallRun`（沿墙顺排）、`wallSlot`（单件靠墙）、`centerCluster`
 *   （居中成簇）、`centerSlot`（单件居中）。十种组语式都由这四种拼出来，
 *   新增组语式不需要改这一层。
 */

import { halfAtYaw } from '../math/yaw.js';
import type { RectBounds } from '../geometry/placement/clearance.js';

/** 室内正交矩形（局部米；与 RectBounds 同形）。 */
export type RoomRect = RectBounds;

/** 由两条对角坐标构造矩形（自动收边，传入顺序不敏感）。 */
function RoomRect(u0: number, v0: number, u1: number, v1: number): RoomRect {
  return { u0: Math.min(u0, u1), u1: Math.max(u0, u1), v0: Math.min(v0, v1), v1: Math.max(v0, v1) };
}

export type WallSide = 'u-' | 'u+' | 'v-' | 'v+';

/** 靠墙件的贴墙余量：0.2 m 让橱柜背后不至于嵌进墙里。 */
export const WALL_INSET = 0.2;

/** 同一排里两件之间的缝：够人看见"这是两件"，又不至于读成零散。 */
export const RUN_GAP = 0.12;

/** 沿排扫位时的步进：0.3 m 一档，比门宽细，又不会为 1 cm 反复试。 */
const SCAN_STEP = 0.3;

/** 一件的占地尺寸 `[宽 w（沿墙展开）, 深 d（朝房间内）]`。 */
export type Size2 = readonly [number, number];

export interface Slot {
  readonly rect: RoomRect;
  /** 件自身 yaw（相对地块）：`front`（件局部 +Z）始终朝房间内侧。 */
  readonly yawLocal: number;
}

/** "这个矩形能不能放"——由调用方决定含哪些禁区与容差。 */
export type FreeCheck = (rect: RoomRect) => boolean;

/** 墙沿哪个轴展开：`v-`/`v+` 沿 u，`u-`/`u+` 沿 v。 */
export function sideRunsAlongU(side: WallSide): boolean {
  return side === 'v-' || side === 'v+';
}

/**
 * 单件靠墙：给定侧与"沿墙坐标"，算出占地矩形与朝向。
 *
 * 尺寸的转置是这里最容易错的地方：靠 `u` 边的件，其"宽 w"是沿 v 展开的，"深 d"朝 u 进房间。
 * `turned` 表示这件绕竖轴转了 90°——此时占地换成"深沿墙、宽进房"，朝向也加 90°。
 * 为什么需要转：3 m 进深的房间放不下 1.9 m 深的床（会把通行带堵死），
 * 但把床转过来贴着墙放就成立；不允许转，等于把小房间的家具池砍掉一半。
 */
export function wallSlot(side: WallSide, room: RoomRect, size: Size2, along: number, turned = false): Slot {
  const [w, d] = turned ? [size[1], size[0]] : size;
  const turn = turned ? Math.PI / 2 : 0;
  if (side === 'u-') {
    const u = room.u0 + WALL_INSET + d / 2;
    return { rect: RoomRect(u - d / 2, along - w / 2, u + d / 2, along + w / 2), yawLocal: Math.PI / 2 + turn };
  }
  if (side === 'u+') {
    const u = room.u1 - WALL_INSET - d / 2;
    return { rect: RoomRect(u - d / 2, along - w / 2, u + d / 2, along + w / 2), yawLocal: -Math.PI / 2 + turn };
  }
  if (side === 'v-') {
    const v = room.v0 + WALL_INSET + d / 2;
    return { rect: RoomRect(along - w / 2, v - d / 2, along + w / 2, v + d / 2), yawLocal: 0 + turn };
  }
  const v = room.v1 - WALL_INSET - d / 2;
  return { rect: RoomRect(along - w / 2, v - d / 2, along + w / 2, v + d / 2), yawLocal: Math.PI + turn };
}

/** 这面墙沿"排布轴"的可用区间（已扣墙内两端的贴角余量）。 */
export function wallSpan(side: WallSide, room: RoomRect): { low: number; high: number } {
  const margin = 0.15;
  return sideRunsAlongU(side)
    ? { low: room.u0 + margin, high: room.u1 - margin }
    : { low: room.v0 + margin, high: room.v1 - margin };
}

/**
 * 沿墙顺排：把一串尺寸按顺序贴到同一面墙上，返回全部落位；这段墙放不下就返回 null。
 *
 * 扫位从墙的一端往另一端走，遇到放不下的位置（门、通行带、已落件）就往前挪一档再试——
 * 这样一排货架会自然"让开"门口的通行带，而不是整排作废。
 */
export function wallRun(
  side: WallSide,
  room: RoomRect,
  sizes: readonly Size2[],
  isFree: FreeCheck,
  gap = RUN_GAP,
): Slot[] | null {
  if (sizes.length === 0) return null;
  // 先试"正面贴墙"，不行再整排转 90°：一排货架横着放不下时，贴着墙角竖过来往往就成立了。
  const straight = runPass(side, room, sizes, isFree, gap, false);
  return straight ?? runPass(side, room, sizes, isFree, gap, true);
}

function runPass(
  side: WallSide,
  room: RoomRect,
  sizes: readonly Size2[],
  isFree: FreeCheck,
  gap: number,
  turned: boolean,
): Slot[] | null {
  const span = wallSpan(side, room);
  const along = (size: Size2): number => (turned ? size[1] : size[0]);
  const total = sizes.reduce((sum, size) => sum + along(size), 0) + gap * (sizes.length - 1);
  if (total > span.high - span.low) return null;

  for (let start = span.low; start + total <= span.high + 1e-6; start += SCAN_STEP) {
    const slots: Slot[] = [];
    let cursor = start;
    let ok = true;
    for (const size of sizes) {
      const slot = wallSlot(side, room, size, cursor + along(size) / 2, turned);
      if (!isFree(slot.rect)) {
        ok = false;
        break;
      }
      slots.push(slot);
      cursor += along(size) + gap;
    }
    if (ok) return slots;
  }
  return null;
}

/** 居中单件（可转 90°）。 */
export function centerSlot(size: Size2, u: number, v: number, turned = false): Slot {
  const [w, d] = turned ? [size[1], size[0]] : size;
  return { rect: RoomRect(u - w / 2, v - d / 2, u + w / 2, v + d / 2), yawLocal: turned ? Math.PI / 2 : 0 };
}

/**
 * 居中成簇：主件落在房间中心附近，其余绕它排（先正前，再左右，最后背后）。
 *
 * 为什么按"正前 → 左右 → 背后"这个顺序：工位簇读的是"桌前有人坐"，休息环读的是"围一圈"。
 * 前排与左右先占，构图一定是"对着中心"的；背后那一位最后才用，因为它读作"背对"。
 *
 * 为什么不是"死钉在正中心"：通行带是从门拉到房间中心的，正中心多半被带占住——
 * 钉死的写法会让所有居中组在小房间里永久失败，房间变空。所以中心只当**锚点**，
 * 按中心 → 四向一格 → 四向两格 的顺序找一个放得下的位置，整组随锚点一起平移。
 */
export function centerCluster(
  room: RoomRect,
  sizes: readonly Size2[],
  isFree: FreeCheck,
  step?: number,
): Slot[] | null {
  if (sizes.length === 0) return null;
  const [main, ...rest] = sizes as [Size2, ...Size2[]];
  const cu = (room.u0 + room.u1) / 2;
  const cv = (room.v0 + room.v1) / 2;
  const reach = step ?? Math.max(main[1], ...rest.map((size) => size[1])) / 2 + 0.75;
  const offsets: readonly (readonly [number, number])[] = [
    [0, reach],
    [-reach, 0],
    [reach, 0],
    [0, -reach],
  ];
  const anchors = anchorOffsets();

  for (const [du, dv] of anchors) {
    const au = cu + du;
    const av = cv + dv;
    const head = centerSlot(main, au, av);
    if (!isFree(head.rect)) continue;
    const slots: Slot[] = [head];
    let ok = true;
    for (const [index, size] of rest.entries()) {
      const offset = offsets[index];
      if (!offset) {
        ok = false;
        break;
      }
      const candidate = centerSlot(size, au + offset[0], av + offset[1]);
      if (!isFree(candidate.rect)) {
        ok = false;
        break;
      }
      slots.push(candidate);
    }
    if (ok) return slots;
  }
  return null;
}

/** 锚点试探顺序：中心 → 四向 0.6 m → 四向 1.2 m（固定顺序，保证同 seed 同结果）。 */
function anchorOffsets(step = 0.6): (readonly [number, number])[] {
  const out: (readonly [number, number])[] = [[0, 0]];
  for (const k of [1, 2]) {
    out.push([0, k * step], [-k * step, 0], [k * step, 0], [0, -k * step]);
  }
  return out;
}

/**
 * 件正面（件局部 +Z）在局部 (u, v) 里的单位向量。
 *
 * 口径：`wallSlot` 给 `v-` 墙的 `yawLocal = 0`，正面朝 +v（进房间）；
 * `u-` 墙 `yawLocal = π/2`，正面朝 +u。所以 `front = (sin yaw, cos yaw)`，
 * 而不是常见的 `(cos, sin)`——写反了副件会站到主件背后去。
 */
export function frontOf(slot: Slot): { du: number; dv: number } {
  return { du: Math.sin(slot.yawLocal), dv: Math.cos(slot.yawLocal) };
}

/**
 * 关系件 · 面对：把「主件 + 副件」当成**一个整体**先摆，再切回两件。
 *
 * 为什么不是一个件一个件摆：主件先落在墙边/中心，副件再往正前方推，
 * 主件并不知道自己前面还剩多少地方——正面朝墙 0.9 m 的房里推 1.05 m，
 * 副件就出墙了，整组降档成"只有桌子"。当成一个整体摆，
 * 「桌 + 椅」的进深就是一次贴墙的厚度，能不能放得下一眼就判出来。
 *
 * 单位：`size` 是整体占地 `[横向, 沿正面]`；`main` / `sat` 是两件在整体里的位置
 * （`p` 横向、`q` 沿正面，原点在整体左下角，正面 = +q）。
 */
export interface FacingPair {
  readonly size: Size2;
  readonly main: { readonly p0: number; readonly p1: number; readonly q0: number; readonly q1: number };
  readonly sat: { readonly p0: number; readonly p1: number; readonly q0: number; readonly q1: number };
}

/** 副件与主件之间的净距（米）：留给"人坐进去/站起来"的那一段。 */
export const FACING_GAP = 0.45;

export function facingUnit(mainSize: Size2, satSize: Size2, gap = FACING_GAP): FacingPair {
  const width = Math.max(mainSize[0], satSize[0]);
  const depth = mainSize[1] + gap + satSize[1];
  return {
    size: [width, depth],
    main: { p0: (width - mainSize[0]) / 2, p1: (width + mainSize[0]) / 2, q0: 0, q1: mainSize[1] },
    sat: { p0: (width - satSize[0]) / 2, p1: (width + satSize[0]) / 2, q0: mainSize[1] + gap, q1: depth },
  };
}

/**
 * 把整体拆回两件：`unit` 是整体落好的位（靠墙或居中），副件朝向与主件相反（差 π）。
 *
 * 坐标口径与 `frontOf` 一致：整体局部 +v 是正面，落位后按 `unit.yawLocal` 转回去。
 */
export function facingSlots(
  unit: Slot,
  pair: FacingPair,
): { main: Slot; sat: Slot } {
  const c = Math.cos(unit.yawLocal);
  const s = Math.sin(unit.yawLocal);
  const uc = { p: pair.size[0] / 2, q: pair.size[1] / 2 };
  const rc = { u: (unit.rect.u0 + unit.rect.u1) / 2, v: (unit.rect.v0 + unit.rect.v1) / 2 };
  const toLocal = (p: number, q: number) => ({
    u: rc.u + (p - uc.p) * c + (q - uc.q) * s,
    v: rc.v - (p - uc.p) * s + (q - uc.q) * c,
  });
  const part = (
    box: { p0: number; p1: number; q0: number; q1: number },
    extraYaw: number,
  ): Slot => {
    const center = toLocal((box.p0 + box.p1) / 2, (box.q0 + box.q1) / 2);
    const across = box.p1 - box.p0;
    const along = box.q1 - box.q0;
    // 正面沿 u（转 90°）时，横向与沿正面两个方向在世界轴上互换。
    const halfU = Math.abs(c) >= 0.5 ? across / 2 : along / 2;
    const halfV = Math.abs(c) >= 0.5 ? along / 2 : across / 2;
    return {
      rect: RoomRect(center.u - halfU, center.v - halfV, center.u + halfU, center.v + halfV),
      yawLocal: unit.yawLocal + extraYaw,
    };
  };
  return { main: part(pair.main, 0), sat: part(pair.sat, Math.PI) };
}

/**
 * 关系件 · 围坐：副件绕主件取位（正前 → 左 → 右 → 背后），**每一件都转向主件**。
 *
 * 与 `centerCluster` 的差别只在朝向：簇是"对着同一个方向"，环是"互相看着"。
 * 休息环、会议桌这类读法全靠这个；朝向错了就是四个柜子围着桌子各看各的。
 */
export function ringSlots(
  main: Slot,
  sizes: readonly Size2[],
  isFree: FreeCheck,
  reach?: number,
  start = 0,
): Slot[] | null {
  const front = frontOf(main);
  const perp = { du: -front.dv, dv: front.du };
  const mainC = { u: (main.rect.u0 + main.rect.u1) / 2, v: (main.rect.v0 + main.rect.v1) / 2 };
  const radius =
    reach ??
    Math.max((main.rect.u1 - main.rect.u0) / 2, (main.rect.v1 - main.rect.v0) / 2) +
      Math.max(...sizes.map((size) => Math.max(size[0], size[1]))) / 2 +
      0.35;
  const directions = [
    { du: front.du, dv: front.dv },
    { du: -perp.du, dv: -perp.dv },
    { du: perp.du, dv: perp.dv },
    { du: -front.du, dv: -front.dv },
  ];
  const slots: Slot[] = [main];
  for (const [index, size] of sizes.entries()) {
    const dir = directions[(index + start) % directions.length];
    if (!dir) return null;
    const cu = mainC.u + dir.du * radius;
    const cv = mainC.v + dir.dv * radius;
    // 朝向主件：front 指回中心 → yaw = atan2(du, dv)（与 `frontOf` 同一口径）。
    const yawLocal = Math.atan2(-dir.du, -dir.dv);
    const half = halfAtYaw(size, yawLocal);
    const slot: Slot = { rect: RoomRect(cu - half.hu, cv - half.hv, cu + half.hu, cv + half.hv), yawLocal };
    if (!isFree(slot.rect)) return null;
    slots.push(slot);
  }
  return slots;
}

/** 打乱朝向顺序：同一间房每次换一面墙起排，避免"所有房间都从左墙开始摆"。 */
export function shuffledSides(rng: () => number): WallSide[] {
  const sides: WallSide[] = ['v-', 'u-', 'u+', 'v+'];
  for (let i = sides.length - 1; i > 0; i--) {
    const j = Math.floor(rng() * (i + 1));
    [sides[i], sides[j]] = [sides[j]!, sides[i]!];
  }
  return sides;
}

/** 长边优先：靠墙的组优先落在长墙上，短墙上塞一排货架读起来就是硬塞。 */
export function sidesByLength(room: RoomRect): WallSide[] {
  const width = room.u1 - room.u0;
  const depth = room.v1 - room.v0;
  return width >= depth ? ['v-', 'v+', 'u-', 'u+'] : ['u-', 'u+', 'v-', 'v+'];
}











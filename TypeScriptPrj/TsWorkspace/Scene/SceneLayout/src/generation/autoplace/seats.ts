/**
 * 座位枚举：按亲和类型在房间内生成候选座位点，并按形状对齐度筛朝向。
 * 亲和专属枚举走生成器策略表（`primaryGenerators`），散点兜底对每种亲和都补一组；
 * 纯几何 + 受控抽样，不做评分排序（评分见 score.ts）。
 */
import { Rng } from "scene-framework";
import { clamp, LAYOUT_EPS } from "../../util/num.js";
import { extentOf } from "../../assignment/assets.js";
import type {
  NormalizedAssetSpec,
  NormalizedVariantSpec,
  PropAffinity,
} from "../../assignment/assets.js";
import type { AutoKeepOut, Box, GroupState, Seat } from "./types.js";
import { insideRoom } from "./geometry.js";
import type { LayoutRoom } from "../../plan.js";
import type { SpatialMetrics } from "../../geo/spatial.js";
import {
  CLUSTER_SAMPLE_ATTEMPTS,
  CLUSTER_SPREAD_DEFAULT,
  SCATTER_SEATS_DECOR,
  SCATTER_SEATS_SOLID,
  SEAT_JITTER,
} from "./constants.js";

const EPS = LAYOUT_EPS;

/** center 亲和的归一化抽样点序列（沿 x / z 双向复用）。 */
const CENTER_FRACTIONS = [0.5, 0.32, 0.68, 0.16, 0.84];

export interface SeatRequest {
  readonly room: LayoutRoom;
  readonly asset: NormalizedAssetSpec;
  readonly variant: NormalizedVariantSpec;
  readonly affinity: PropAffinity;
  readonly longAxis: "x" | "z";
  readonly axis: "auto" | "x" | "z";
  readonly center: { x: number; z: number };
  readonly groupState?: GroupState;
  readonly doorZones: readonly Box[];
  readonly keepOut: readonly AutoKeepOut[];
  readonly spatial: SpatialMetrics;
  readonly rng: Rng;
}

interface GenContext {
  readonly req: SeatRequest;
  readonly push: (x: number, z: number, yaw: number) => void;
}

type SeatGenerator = (yaw: number, ctx: GenContext) => void;

/** 净空边界：扣掉两侧净空后，某朝向占地盒可落位的轴向区间。 */
function bounds(room: LayoutRoom, extents: { ex: number; ez: number }, clearance: number) {
  return {
    minX: room.min.x + clearance + extents.ex,
    maxX: room.max.x - clearance - extents.ex,
    minZ: room.min.z + clearance + extents.ez,
    maxZ: room.max.z - clearance - extents.ez,
  };
}

export function buildSeats(request: SeatRequest): Seat[] {
  const { room, asset, variant, affinity, rng, spatial } = request;
  const clearance = asset.clearance;
  const yaws = preferredYaws(asset, variant, room, yawOptionsOfAsset(asset, variant));
  const seats: Seat[] = [];

  const push = (x: number, z: number, yaw: number): void => {
    const extents = extentOf(asset, yaw, variant.scale);
    const box: Box = { minX: x - extents.ex, minZ: z - extents.ez, maxX: x + extents.ex, maxZ: z + extents.ez };
    if (!insideRoom(box, room, clearance)) return;
    seats.push({ x, z, yaw, ex: extents.ex, ez: extents.ez, jitter: rng.next() * spatial.seatJitter });
  };

  const ctx: GenContext = { req: request, push };

  for (const yaw of yaws) {
    primaryGenerators[affinity]?.(yaw, ctx);
    // 每种亲和都补一组散点：房间被门洞挤窄时不至于一个合法位置都没有。
    genScatter(yaw, ctx);
  }

  return seats;
}

/** 亲和专属生成器：`scatter` 亲和无专属枚举，恒走散点兜底。 */
const primaryGenerators: Partial<Record<PropAffinity, SeatGenerator>> = {
  wall: genWall,
  corner: genCorner,
  center: genCenter,
  line: genLine,
  cluster: genCluster,
};

function genWall(yaw: number, { req, push }: GenContext): void {
  const extents = extentOf(req.asset, yaw, req.variant.scale);
  const clearance = req.asset.clearance;
  const { minX, maxX, minZ, maxZ } = bounds(req.room, extents, clearance);
  const step = Math.max(1.1, Math.min(2.6, extents.ex * 2 + 0.5));
  if (maxX >= minX - EPS) {
    for (let x = minX; x <= maxX + EPS; x += step) {
      const jitter = req.rng.float(-SEAT_JITTER, SEAT_JITTER);
      const px = clamp(x + jitter, minX, maxX);
      push(px, req.room.min.z + clearance + extents.ez, yaw);
      push(px, req.room.max.z - clearance - extents.ez, yaw);
    }
  }
  if (maxZ >= minZ - EPS) {
    for (let z = minZ; z <= maxZ + EPS; z += step) {
      const jitter = req.rng.float(-SEAT_JITTER, SEAT_JITTER);
      const pz = clamp(z + jitter, minZ, maxZ);
      push(req.room.min.x + clearance + extents.ex, pz, yaw);
      push(req.room.max.x - clearance - extents.ex, pz, yaw);
    }
  }
}

function genCorner(yaw: number, { req, push }: GenContext): void {
  const extents = extentOf(req.asset, yaw, req.variant.scale);
  const clearance = req.asset.clearance;
  const xs = [req.room.min.x + clearance + extents.ex, req.room.max.x - clearance - extents.ex];
  const zs = [req.room.min.z + clearance + extents.ez, req.room.max.z - clearance - extents.ez];
  for (const x of xs) for (const z of zs) push(x, z, yaw);
}

function genCenter(yaw: number, { req, push }: GenContext): void {
  const extents = extentOf(req.asset, yaw, req.variant.scale);
  const clearance = req.asset.clearance;
  const { minX, maxX, minZ, maxZ } = bounds(req.room, extents, clearance);
  if (maxX < minX - EPS || maxZ < minZ - EPS) return;
  const spanX = maxX - minX;
  const spanZ = maxZ - minZ;
  for (const fx of CENTER_FRACTIONS) {
    for (const fz of CENTER_FRACTIONS) {
      push(minX + spanX * fx, minZ + spanZ * fz, yaw);
    }
  }
}

function genLine(yaw: number, { req, push }: GenContext): void {
  const extents = extentOf(req.asset, yaw, req.variant.scale);
  const clearance = req.asset.clearance;
  const axis = req.axis === "auto" ? req.longAxis : req.axis;
  const fallbackOffset = (axis === "x" ? req.center.z : req.center.x) + req.rng.float(-1.6, 1.6);
  const offset = req.groupState?.offset ?? fallbackOffset;
  if (axis === "x") {
    const { minX, maxX, minZ, maxZ } = bounds(req.room, extents, clearance);
    const step = Math.max(1.2, extents.ex * 2 + 0.4);
    const z = clamp(offset, minZ, maxZ);
    for (let x = minX; x <= maxX + EPS; x += step) {
      push(clamp(x + req.rng.float(-SEAT_JITTER, SEAT_JITTER), minX, maxX), z, yaw);
    }
  } else {
    const { minX, maxX, minZ, maxZ } = bounds(req.room, extents, clearance);
    const step = Math.max(1.2, extents.ez * 2 + 0.4);
    const x = clamp(offset, minX, maxX);
    for (let z = minZ; z <= maxZ + EPS; z += step) {
      push(x, clamp(z + req.rng.float(-SEAT_JITTER, SEAT_JITTER), minZ, maxZ), yaw);
    }
  }
}

function genCluster(yaw: number, { req, push }: GenContext): void {
  const extents = extentOf(req.asset, yaw, req.variant.scale);
  const clearance = req.asset.clearance;
  const { minX, maxX, minZ, maxZ } = bounds(req.room, extents, clearance);
  if (maxX < minX - EPS || maxZ < minZ - EPS) return;
  const anchor = req.groupState;
  const spread = req.asset.cluster?.spread ?? CLUSTER_SPREAD_DEFAULT;
  const ax = anchor?.x ?? req.center.x;
  const az = anchor?.z ?? req.center.z;
  for (let attempt = 0; attempt < CLUSTER_SAMPLE_ATTEMPTS; attempt++) {
    push(
      clamp(ax + req.rng.float(-spread, spread), minX, maxX),
      clamp(az + req.rng.float(-spread, spread), minZ, maxZ),
      yaw,
    );
  }
}

function genScatter(yaw: number, { req, push }: GenContext): void {
  const extents = extentOf(req.asset, yaw, req.variant.scale);
  const clearance = req.asset.clearance;
  const { minX, maxX, minZ, maxZ } = bounds(req.room, extents, clearance);
  if (maxX < minX - EPS || maxZ < minZ - EPS) return;
  const attempts = req.asset.solid ? SCATTER_SEATS_SOLID : SCATTER_SEATS_DECOR;
  for (let attempt = 0; attempt < attempts; attempt++) {
    push(req.rng.float(minX, maxX), req.rng.float(minZ, maxZ), yaw);
  }
}

function yawOptionsOfAsset(asset: NormalizedAssetSpec, variant: NormalizedVariantSpec): number[] {
  if (variant.yaw !== undefined) return [variant.yaw];
  return asset.rotatable ? [0, Math.PI / 2] : [0];
}

/**
 * 朝向对齐度：纯形状比公式，不含任何尺寸/比例阈值。
 *
 * 记 `E = 1 - 短边/长边`（0 = 正方形，→1 = 细长），则
 * `alignment(yaw) = E_room × E_prop(yaw)`，且只有长边同向时非零。
 * 方形房间或方形件的 E 为 0，两个朝向得分相同，都保留；
 * 非方形件在非方房间里只有一个朝向得分非零——这是几何上的最优解，不是经验规则。
 */
function orientationAlignment(extents: { ex: number; ez: number }, room: LayoutRoom): number {
  const width = room.max.x - room.min.x;
  const depth = room.max.z - room.min.z;
  const longSpan = Math.max(width, depth);
  const shortSpan = Math.min(width, depth);
  if (longSpan <= EPS || shortSpan <= EPS) return 0;
  const roomElongation = 1 - shortSpan / longSpan;
  const maxExtent = Math.max(extents.ex, extents.ez);
  const minExtent = Math.min(extents.ex, extents.ez);
  if (maxExtent <= EPS) return 0;
  const propElongation = 1 - minExtent / maxExtent;
  const roomLongAxis = width >= depth ? "x" : "z";
  const propLongAxis = extents.ex >= extents.ez ? "x" : "z";
  return roomLongAxis === propLongAxis ? roomElongation * propElongation : 0;
}

/** 保留对齐度最高的朝向；全部为 0（方房间/方件）时原样保留。 */
function preferredYaws(
  asset: NormalizedAssetSpec,
  variant: NormalizedVariantSpec,
  room: LayoutRoom,
  yaws: number[],
): number[] {
  if (yaws.length < 2) return yaws;
  const scored = yaws.map((yaw) => ({
    yaw,
    alignment: orientationAlignment(extentOf(asset, yaw, variant.scale), room),
  }));
  const best = Math.max(...scored.map((entry) => entry.alignment));
  if (best <= EPS) return yaws;
  return scored.filter((entry) => entry.alignment >= best - EPS).map((entry) => entry.yaw);
}

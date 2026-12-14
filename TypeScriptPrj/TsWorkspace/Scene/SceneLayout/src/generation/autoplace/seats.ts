/**
 * 座位枚举：按亲和类型在房间内生成候选座位点，并按形状对齐度筛朝向。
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

const EPS = LAYOUT_EPS;

/** 散点候选席位数：实体掩体与可穿行装饰分别设抽样预算（非几何量）。 */
const SCATTER_SEATS = 10;
const DECOR_SCATTER_SEATS = 40;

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

  const forWall = (yaw: number): void => {
    const extents = extentOf(asset, yaw, variant.scale);
    const step = Math.max(1.1, Math.min(2.6, extents.ex * 2 + 0.5));
    const minX = room.min.x + clearance + extents.ex;
    const maxX = room.max.x - clearance - extents.ex;
    const minZ = room.min.z + clearance + extents.ez;
    const maxZ = room.max.z - clearance - extents.ez;
    if (maxX >= minX - EPS) {
      for (let x = minX; x <= maxX + EPS; x += step) {
        const jitter = rng.float(-0.3, 0.3);
        const px = clamp(x + jitter, minX, maxX);
        push(px, room.min.z + clearance + extents.ez, yaw);
        push(px, room.max.z - clearance - extents.ez, yaw);
      }
    }
    if (maxZ >= minZ - EPS) {
      for (let z = minZ; z <= maxZ + EPS; z += step) {
        const jitter = rng.float(-0.3, 0.3);
        const pz = clamp(z + jitter, minZ, maxZ);
        push(room.min.x + clearance + extents.ex, pz, yaw);
        push(room.max.x - clearance - extents.ex, pz, yaw);
      }
    }
  };

  const forCorners = (yaw: number): void => {
    const extents = extentOf(asset, yaw, variant.scale);
    const xs = [room.min.x + clearance + extents.ex, room.max.x - clearance - extents.ex];
    const zs = [room.min.z + clearance + extents.ez, room.max.z - clearance - extents.ez];
    for (const x of xs) for (const z of zs) push(x, z, yaw);
  };

  const forCenter = (yaw: number): void => {
    const extents = extentOf(asset, yaw, variant.scale);
    const minX = room.min.x + clearance + extents.ex;
    const maxX = room.max.x - clearance - extents.ex;
    const minZ = room.min.z + clearance + extents.ez;
    const maxZ = room.max.z - clearance - extents.ez;
    if (maxX < minX - EPS || maxZ < minZ - EPS) return;
    const spanX = maxX - minX;
    const spanZ = maxZ - minZ;
    for (const fx of [0.5, 0.32, 0.68, 0.16, 0.84]) {
      for (const fz of [0.5, 0.32, 0.68, 0.16, 0.84]) {
        push(minX + spanX * fx, minZ + spanZ * fz, yaw);
      }
    }
  };

  const forLine = (yaw: number): void => {
    const extents = extentOf(asset, yaw, variant.scale);
    const axis = request.axis === "auto" ? request.longAxis : request.axis;
    const fallbackOffset = (axis === "x" ? request.center.z : request.center.x) + rng.float(-1.6, 1.6);
    const offset = request.groupState?.offset ?? fallbackOffset;
    if (axis === "x") {
      const minX = room.min.x + clearance + extents.ex;
      const maxX = room.max.x - clearance - extents.ex;
      const step = Math.max(1.2, extents.ex * 2 + 0.4);
      const z = clamp(offset, room.min.z + clearance + extents.ez, room.max.z - clearance - extents.ez);
      for (let x = minX; x <= maxX + EPS; x += step) {
        push(clamp(x + rng.float(-0.3, 0.3), minX, maxX), z, yaw);
      }
    } else {
      const minZ = room.min.z + clearance + extents.ez;
      const maxZ = room.max.z - clearance - extents.ez;
      const step = Math.max(1.2, extents.ez * 2 + 0.4);
      const x = clamp(offset, room.min.x + clearance + extents.ex, room.max.x - clearance - extents.ex);
      for (let z = minZ; z <= maxZ + EPS; z += step) {
        push(x, clamp(z + rng.float(-0.3, 0.3), minZ, maxZ), yaw);
      }
    }
  };

  const forCluster = (yaw: number): void => {
    const extents = extentOf(asset, yaw, variant.scale);
    const minX = room.min.x + clearance + extents.ex;
    const maxX = room.max.x - clearance - extents.ex;
    const minZ = room.min.z + clearance + extents.ez;
    const maxZ = room.max.z - clearance - extents.ez;
    if (maxX < minX - EPS || maxZ < minZ - EPS) return;
    const anchor = request.groupState;
    const spread = asset.cluster?.spread ?? 3.2;
    const ax = anchor?.x ?? request.center.x;
    const az = anchor?.z ?? request.center.z;
    for (let attempt = 0; attempt < 8; attempt++) {
      push(
        clamp(ax + rng.float(-spread, spread), minX, maxX),
        clamp(az + rng.float(-spread, spread), minZ, maxZ),
        yaw,
      );
    }
  };

  const forScatter = (yaw: number): void => {
    const extents = extentOf(asset, yaw, variant.scale);
    const minX = room.min.x + clearance + extents.ex;
    const maxX = room.max.x - clearance - extents.ex;
    const minZ = room.min.z + clearance + extents.ez;
    const maxZ = room.max.z - clearance - extents.ez;
    if (maxX < minX - EPS || maxZ < minZ - EPS) return;
    const attempts = asset.solid ? SCATTER_SEATS : DECOR_SCATTER_SEATS;
    for (let attempt = 0; attempt < attempts; attempt++) {
      push(rng.float(minX, maxX), rng.float(minZ, maxZ), yaw);
    }
  };

  for (const yaw of yaws) {
    if (affinity === "wall") forWall(yaw);
    else if (affinity === "corner") forCorners(yaw);
    else if (affinity === "center") forCenter(yaw);
    else if (affinity === "line") forLine(yaw);
    else if (affinity === "cluster") forCluster(yaw);
    // 每种 affinity 都补一组散点：房间被门洞挤窄时不至于一个合法位置都没有。
    forScatter(yaw);
  }

  return seats;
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

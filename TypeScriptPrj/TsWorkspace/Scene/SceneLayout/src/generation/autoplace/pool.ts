/**
 * 候选池与选件：房级尺寸预筛、配额排除、资产 + 变体抽取。纯决策，不生成坐标。
 */
import { Rng } from "scene-framework";
import { globalCapOf, useCapOf } from "./caps.js";
import {
  variantOf,
  weightedPick,
  type AssetPoolCache,
  type AssetPoolSlot,
} from "../../assignment/assets.js";
import type { NormalizedAssetSpec, NormalizedVariantSpec } from "../../assignment/assets.js";
import type { GroupState } from "./types.js";
import type { LayoutRoom } from "../../plan.js";
import { LAYOUT_EPS } from "../../util/num.js";

const EPS = LAYOUT_EPS;

/**
 * 房级尺寸预筛：扣掉两侧净空后，资产是否可能有任何合法座位。
 *
 * 只判尺寸，不判障碍（那要等实际座位枚举）。作用是砍掉"必然被拒"的候选：
 * 大件在窄屋里被反复抽中、反复全否，是单件平均 190 次抽取的主要来源之一。
 * 取最小缩放变体判断，保证不漏掉"小规格能塞进去"的资产。
 */
export function fitAssetsForRoom(
  assets: readonly NormalizedAssetSpec[],
  room: LayoutRoom,
): readonly NormalizedAssetSpec[] {
  const width = room.max.x - room.min.x;
  const depth = room.max.z - room.min.z;
  return assets.filter((asset) => {
    let scale = Infinity;
    for (const variant of variantOf(asset)) scale = Math.min(scale, variant.scale);
    if (!Number.isFinite(scale)) scale = 1;
    const w = asset.size[0] * scale + asset.clearance * 2;
    const d = asset.size[1] * scale + asset.clearance * 2;
    if (width >= w - EPS && depth >= d - EPS) return true;
    return asset.rotatable && width >= d - EPS && depth >= w - EPS;
  });
}

/**
 * 配额预筛：单房同款 / 全图同款已满的资产，直接从本次抽取的候选里剔掉。
 * 交给 `pick` 前一次性算好，避免"抽中 → 判超限 → 排除 → 再抽"的空转。
 */
export function capExcluded(
  pool: readonly NormalizedAssetSpec[],
  className: string,
  uses: ReadonlyMap<string, number>,
  globalUses: ReadonlyMap<string, number>,
  roomCount: number,
): Set<string> {
  const useCap = useCapOf(className);
  const globalCap = globalCapOf(className, roomCount);
  const banned = new Set<string>();
  for (const asset of pool) {
    if ((uses.get(asset.id) ?? 0) >= useCap || (globalUses.get(asset.id) ?? 0) >= globalCap) banned.add(asset.id);
  }
  return banned;
}

/** 选资产 + 变体；同簇装满时换一个资产，避免“一簇全是同一种桶”。 */
export function chooseAsset(request: {
  /** 房间级候选池缓存：角色/材质/主题只算一次，逐次抽取只按排除集过滤。 */
  readonly pools: AssetPoolCache;
  /** 已按类别 × 材质 × 簇主题解析好的槽位候选（含权重索引）。 */
  readonly slot: AssetPoolSlot;
  readonly groupState?: GroupState;
  readonly rng: Rng;
  /** 调用方排除：配额已满或上一个候选排不下的资产。 */
  readonly exclude: ReadonlySet<string>;
}): { asset: NormalizedAssetSpec; variant: NormalizedVariantSpec } | null {
  // 排除集只在"簇装满"时才会增补：直接复用调用方那份，需要写时再拷——
  // 外层每个 item 要重试上百次，逐次 `new Set(上游)` 会把 O(n²) 的拷贝塞进热路径。
  let excluded: ReadonlySet<string> = request.exclude;
  let owned = false;
  for (let attempt = 0; attempt <= request.slot.base.length; attempt++) {
    const asset = request.pools.pick(request.slot, { rng: request.rng, exclude: excluded });
    if (!asset) return null;
    const variant = weightedPick(variantOf(asset), (entry) => entry.weight, request.rng);
    if (!variant) return null;
    if (asset.cluster && request.groupState && request.groupState.count >= asset.cluster.max) {
      if (!owned) {
        excluded = new Set(excluded);
        owned = true;
      }
      (excluded as Set<string>).add(asset.id);
      continue;
    }
    return { asset, variant };
  }
  return null;
}

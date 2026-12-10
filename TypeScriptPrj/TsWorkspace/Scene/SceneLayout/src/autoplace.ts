/**
 * 通用自动排布：房间 + 骨架 + 资产目录 → 物件位置。纯几何，零 THREE。
 *
 * 与“模板”的区别：
 * - 模板是“按房间归一化坐标摆固定几件”，模型与位置绑死；
 * - 自动排布是“先决定空间需求（骨架槽位），再按占地方寸反解能放哪”，
 *   于是新增模型只要声明 size/classes/affinity，就能被自动摆进任意房间。
 *
 * 五条硬约束：
 * 1. 占地完整落在房间内、离墙至少 clearance；
 * 2. 不压门洞缓冲区（保证门能过人、AI 能穿行）；
 * 3. 不与已排布物件相交（含 0.12m 反穿插余量）；
 * 4. 不侵入锚点保留区（出生点、撤离信标、搜刮/刷怪点）；
 * 5. 同房占地覆盖率不超过预算（大模型自然少放，小模型自然多放）。
 */

import { DiagnosticBag, type Diagnostic, type Rng } from "scene-framework";

import type { NormalizedAssetSpec, NormalizedVariantSpec, PropAffinity } from "./assets.js";
import {
  areaOf,
  colliderOf,
  createAssetPoolCache,
  extentOf,
  groupAssetsByClass,
  variantOf,
  weightedPick,
  type AssetPoolCache,
  type AssetPoolSlot,
} from "./assets.js";
import type { RoomArchetype, SlotRole } from "./archetype.js";
import { DEFAULT_MAX_COVERAGE, pickArchetype, resolveSlots } from "./archetype.js";
import { sampleEnvelopeSeat } from "./formation.js";
import { tiltedColliderSize } from "./aabb.js";
import { deriveSpatialMetrics, type SpatialMetrics, type SpatialPolicy } from "./spatial.js";
import { LayoutDiagnosticCode } from "./diagnostics.js";
import {
  collectThemeSpecs,
  companionsOf,
  type ThemeCatalog,
  type ThemeSpec,
} from "./theme.js";
import type { LayoutDoor, LayoutProp, LayoutRoom } from "./plan.js";
import type { NormalizedPurpose } from "./purpose.js";

export interface AutoKeepOut {
  readonly x: number;
  readonly z: number;
  readonly radius: number;
}

export interface AutoLayoutOptions {
  readonly rooms: readonly LayoutRoom[];
  readonly doors: readonly LayoutDoor[];
  readonly assets: readonly NormalizedAssetSpec[];
  readonly archetypes: readonly RoomArchetype[];
  readonly rng: Rng;
  /** 全局密度倍率，默认 1。 */
  readonly densityScale?: number;
  /**
   * 逐房间密度倍率（乘在 `densityScale` 上）：roomId → 系数。
   * 用来让"主仓"密、"值班间"空，而不是全图一个密度。
   */
  readonly densityById?: ReadonlyMap<string, number>;
  /** 可穿行小装饰（solid:false）的额外密度倍率，默认 1。 */
  readonly decorDensityScale?: number;
  /** 全局覆盖率上限，覆盖骨架自身声明。 */
  readonly maxCoverage?: number;
  /** 锚点保留区；自动排布不会把物件放进这些圆里。 */
  readonly keepOut?: readonly AutoKeepOut[];
  /**
   * 房间内可达性守卫：默认开启。开启后，任何会把“门 / 锚点”之间切断的落位都会被否决，
   * 因此密度上调不会把房间封成死胡同——这条约束与模型无关，只看占地。
   */
  readonly keepPassagesOpen?: boolean;
  /** 门洞缓冲区纵深（米）；缺省按 `spatial` 与实际门宽推导。 */
  readonly doorBufferDepth?: number;
  /** 门到房心的主脊通道宽度（米）；缺省按 `spatial` 与实际门宽推导。 */
  readonly spineWidth?: number;
  /** 空间度量的物理覆盖项；缺省用代理半径 0.35m 推导。 */
  readonly spatial?: Partial<SpatialPolicy>;
  /** 主题目录；缺省不启用主题分级（退回旧标签匹配）。 */
  readonly themes?: ThemeCatalog;
  /** 逐房用途身份：roomId → 用途规格；缺省不启用用途分层。 */
  readonly purposeById?: ReadonlyMap<string, NormalizedPurpose>;
}

export interface AutoLayoutResult {
  readonly props: readonly LayoutProp[];
  readonly diagnostics: readonly Diagnostic[];
}

/**
 * 搜索预算（非几何量）：散点候选席位数。
 * 所有净距、门缓冲、主脊、守卫栅格都由 `spatial.ts` 的
 * `SpatialPolicy → SpatialMetrics` 推导；这里只剩抽样次数这类纯计算预算。
 */
const SCATTER_SEATS = 10;
const DECOR_SCATTER_SEATS = 40;
const EPS = 1e-6;

/**
 * 单房同款上限：装饰件靠数量铺底，但不该出现「一房 30 个同样的油壶」。
 * 触顶后该件退出本房候选，抽件自然轮到同槽位的其它模型，观感与多样性同时改善。
 */
const PER_ROOM_USE_CAPS: Readonly<Record<string, number>> = {
  'cover.mass': 5,
  'cover.low': 6,
  'prop.tall': 4,
  'prop.decor': 10,
};

function useCapOf(className: string): number {
  return PER_ROOM_USE_CAPS[className] ?? 8;
}

/**
 * 全图同款上限：单房上限只能挡住"一间屋里堆同款"，跨房仍可累积——
 * 19 间房 × mass 上限 3 = 同一件大柜最多出现 57 次，头部集中度就是这么回来的。
 * 这里按"每间房允许该 class 出现几件"折算成全图上限，超出即排除，
 * 抽件会滑向同槽位的其它模型，而不是让一件模型霸榜整张图。
 */
const PER_ROOM_GLOBAL_QUOTA: Readonly<Record<string, number>> = {
  'cover.mass': 1,
  'cover.low': 1.2,
  'prop.tall': 1.2,
  'prop.decor': 1.5,
};

function globalCapOf(className: string, roomCount: number): number {
  const quota = PER_ROOM_GLOBAL_QUOTA[className] ?? 2.5;
  // 至少留 4 件：房间很少时上限别把该 class 直接掐死，牺牲多样性换可见密度不值得。
  return Math.max(4, Math.round(Math.max(1, roomCount) * quota));
}

interface Box {
  minX: number;
  minZ: number;
  maxX: number;
  maxZ: number;
}

interface PlacedBox extends Box {
  readonly assetId: string;
  /** 非实体（可穿过）的物件不参与通路判定。 */
  readonly solid: boolean;
}

interface Seat {
  x: number;
  z: number;
  yaw: number;
  ex: number;
  ez: number;
  jitter: number;
}

interface GroupState {
  readonly axis: "x" | "z";
  /** line 类：垂直于排列轴的那条中心线坐标；cluster 类无用。 */
  readonly offset: number;
  readonly x: number;
  readonly z: number;
  count: number;
  /** 簇主题（首个落位资产的主题标签）：同簇后续配件优先同主题，形成成套组合。 */
  theme?: string;
}

export function planAutoProps(options: AutoLayoutOptions): AutoLayoutResult {
  const bag = new DiagnosticBag();
  const props: LayoutProp[] = [];
  const keepOut = options.keepOut ?? [];
  const densityScale = options.densityScale ?? 1;
  const decorDensityScale = options.decorDensityScale ?? 1;
  // 用实际最窄门宽推导空间度量：门变窄时主脊、门缓冲、守卫栅格一起收敛。
  const doorWidthMin = options.doors.reduce((min, door) => Math.min(min, door.width), Infinity);
  const spatial = deriveSpatialMetrics(options.spatial, Number.isFinite(doorWidthMin) ? doorWidthMin : 0);
  const doorBufferDepth = options.doorBufferDepth ?? spatial.doorBufferDepth;
  const spineWidth = options.spineWidth ?? spatial.spineWidth;
  // 目录按类别 × 材质预分组一次，选件不再每槽位全目录扫描。
  const assetGroups = groupAssetsByClass(options.assets);
  // 主题目录驱动的入池域；无目录时退回旧标签匹配（themeSpecs 为空）。
  const themeCatalog = options.themes;
  const themeSpecs = themeCatalog ? collectThemeSpecs(options.assets, themeCatalog) : [];
  // 全图同款计数：跨房共享，配合 globalCapOf 压头部集中度。
  const globalUses = new Map<string, number>();
  const placedRoomCount = options.rooms.length;

  for (const room of options.rooms) {
    const width = room.max.x - room.min.x;
    const depth = room.max.z - room.min.z;
    const area = Math.max(0, width) * Math.max(0, depth);
    if (area <= 1) continue;

    // 房间主题：整间房散件优先同域（物流间、市政间、军械间），
    // 让一屋东西像同一个作业现场，而不是五类杂物混撒。
    const roomTheme = themeSpecs.length >= 2 ? pickThemeSpec(themeSpecs, room.role, options.rng) : null;
    // 房间级候选池：角色 / 材质 / 主题分级在一间房里是常量，只有排除集变化。
    // 预筛一次，把"每抽一次就重过滤整个类别池"的重复工作从 19 万次降到每房每槽一次。
    const roomThemeContext = roomTheme ? { primary: roomTheme, companions: companionsOf(roomTheme) } : null;
    // 房间用途身份：与主题分级叠加，选件按用途分层加权、骨架按用途偏好亲和。
    const roomPurpose = options.purposeById?.get(room.id) ?? null;
    // 静尺度不可行的资产先剔出去：净空后连"最小缩放"都塞不进这间房的候选，
    // 每次抽到都只会被 buildSeats 全否掉，白白消耗一次抽取和一次座位枚举。
    const roomAssets = fitAssetsForRoom(options.assets, room);
    const roomGroups = roomAssets.length === options.assets.length ? assetGroups : groupAssetsByClass(roomAssets);
    const pools = createAssetPoolCache(roomGroups, room.role, roomThemeContext, roomPurpose);

    const archetype = pickArchetype(options.archetypes, room.role, area, options.rng, roomTheme, roomPurpose);
    if (!archetype) continue;

    const maxCoverage = Math.min(1, options.maxCoverage ?? archetype.maxCoverage ?? DEFAULT_MAX_COVERAGE);
    const coverageLimit = area * maxCoverage;
    const longAxis: "x" | "z" = width >= depth ? "x" : "z";
    const roomDoors = options.doors.filter((door) => door.a === room.id || door.b === room.id);
    const doorZones = [
      ...buildDoorZones(room, roomDoors, doorBufferDepth, spatial),
      ...buildSpineZones(room, roomDoors, spineWidth, spatial),
    ];
    const center = { x: (room.min.x + room.max.x) / 2, z: (room.min.z + room.max.z) / 2 };

    const placed: PlacedBox[] = [];
    const placedSolid: PlacedBox[] = [];
    const placedDecor: PlacedBox[] = [];
    const groups = new Map<string, GroupState>();
    const uses = new Map<string, number>();
    const guard = options.keepPassagesOpen === false ? null : createPassageGuard(room, roomDoors, keepOut, spatial);
    let covered = 0;
    let index = 0;

    const roomDensity = densityScale * (options.densityById?.get(room.id) ?? 1);
    for (const resolved of resolveSlots(archetype, area, roomDensity, options.rng, decorDensityScale, options.assets, room.role, roomPurpose?.id)) {
      for (let item = 0; item < resolved.count; item++) {
        const group = resolved.slot.group;
        const groupState = group ? groups.get(group) : undefined;
        // 槽位候选只按「类别 × 材质 × 簇主题」取一次；排除集从这个物件的配额状态起步。
        const slot = pools.slot(resolved.slot.class, resolved.material, groupState?.theme, resolved.slotRole);
        const slotExcluded = capExcluded(slot.base, resolved.slot.class, uses, globalUses, placedRoomCount);

        let choice: { asset: NormalizedAssetSpec; variant: NormalizedVariantSpec } | null = null;
        let seat: Seat | null = null;
        let budgetExhausted = false;
        let lastDecor = false;

        // 实体掩体大件排不下时，排除该件、回退同池更小 footprint 的候选再试；
        // 覆盖率预算耗尽或候选池耗尽才放弃这一件。
        for (let attempt = 0; attempt <= slot.base.length; attempt++) {
          const picked = chooseAsset({
            pools,
            slot,
            groupState,
            exclude: slotExcluded,
            rng: options.rng,
          });
          if (!picked) break;
          // 单房同款触顶：把该件排进排除表，下一轮抽同槽位的其它模型。
          if ((uses.get(picked.asset.id) ?? 0) >= useCapOf(resolved.slot.class)) {
            slotExcluded.add(picked.asset.id);
            continue;
          }
          // 全图同款触顶：同一件模型在整张图的占比封顶，避免一屋重复没问题、全图却霸榜。
          if ((globalUses.get(picked.asset.id) ?? 0) >= globalCapOf(resolved.slot.class, placedRoomCount)) {
            slotExcluded.add(picked.asset.id);
            continue;
          }
          lastDecor = !picked.asset.solid;

          const seats = buildSeats({
            room,
            asset: picked.asset,
            variant: picked.variant,
            affinity: resolved.affinity,
            longAxis,
            axis: resolved.slot.axis ?? "auto",
            center,
            groupState,
            doorZones,
            keepOut,
            spatial,
            rng: options.rng,
          });
          const ranked = rankSeats(seats, {
            room,
            affinity: resolved.affinity,
            asset: picked.asset,
            center,
            placedSolid,
            placedDecor,
            doorZones,
            keepOut,
            groupState,
            spatial,
            ...(resolved.slotRole ? { slotRole: resolved.slotRole } : {}),
          });

          let candidateSeat: Seat | null = null;
          for (const candidate of ranked.slice(0, spatial.guardCandidates)) {
            // 可穿行装饰不计入掩体覆盖率预算：预算只约束会挡路的实体掩体。
            if (!lastDecor) {
              const candidateArea = areaOf(picked.asset, picked.variant.scale) * picked.asset.coverageWeight;
              if (covered + candidateArea > coverageLimit) {
                budgetExhausted = true;
                break;
              }
            }
            if (guard && picked.asset.solid && !guard.allows([
              ...placed,
              {
                minX: candidate.x - candidate.ex,
                minZ: candidate.z - candidate.ez,
                maxX: candidate.x + candidate.ex,
                maxZ: candidate.z + candidate.ez,
                assetId: picked.asset.id,
                solid: true,
              },
            ])) {
              continue; // 会把门 / 锚点切断，换下一个座位
            }
            candidateSeat = candidate;
            break;
          }

          if (budgetExhausted) break;
          if (candidateSeat) {
            choice = picked;
            seat = candidateSeat;
            break;
          }
          // 无合法座位：实体件排除后重试更小候选；装饰件跳过这一件。
          if (lastDecor) break;
          slotExcluded.add(picked.asset.id);
        }

        if (!choice || !seat) {
          bag.info(
            budgetExhausted ? LayoutDiagnosticCode.PropCoverageBudget : LayoutDiagnosticCode.PropNoSeat,
            budgetExhausted
              ? `房间 ${room.id} 的覆盖率预算（${Math.round(maxCoverage * 100)}%）已用尽，跳过剩余 ${resolved.slot.class}`
              : `房间 ${room.id} 的槽位 ${resolved.slot.class} 找不到合法位置`,
            { path: `rooms.${room.id}` },
          );
          if (lastDecor) continue;
          break;
        }

        const decor = !choice.asset.solid;

        const footprintArea = areaOf(choice.asset, choice.variant.scale) * choice.asset.coverageWeight;

        const asset = choice.asset;
        const variant = choice.variant;
        const layers = asset.stack ? Math.max(1, Math.min(asset.stack.maxLayers, variant.layers ?? 1)) : 1;

        // 槽位包络：在已通过过滤的座位上做小幅位置/yaw/倾斜扰动；包络缺省时原样保留。
        const envelope = resolved.slot.random;
        let finalX = seat.x;
        let finalZ = seat.z;
        let finalYaw = seat.yaw;
        let finalRx = 0;
        let finalRz = 0;
        let finalExt = { ex: seat.ex, ez: seat.ez };
        if (envelope) {
          const envSeat = sampleEnvelopeSeat(
            { kind: "row", random: envelope },
            {
              host: { x: seat.x, z: seat.z, ex: seat.ex, ez: seat.ez },
              item: { ex: seat.ex, ez: seat.ez },
              bounds: { minX: room.min.x, maxX: room.max.x, minZ: room.min.z, maxZ: room.max.z },
              metrics: spatial,
              rng: options.rng,
            },
            { x: seat.x, z: seat.z, yaw: seat.yaw },
          );
          const envBox: Box = {
            minX: envSeat.x - seat.ex,
            minZ: envSeat.z - seat.ez,
            maxX: envSeat.x + seat.ex,
            maxZ: envSeat.z + seat.ez,
          };
          // 包络后的座位必须重新过房间/门/锚点/障碍过滤；不通过就回退到原座位，
          // 避免扰动把物件推进搜刮/刷怪点或切断走位。
          const envOthers = decor ? placedDecor : placedSolid;
          const envGap = decor ? spatial.decorGap : spatial.itemGap;
          const envValid =
            insideRoom(envBox, room, asset.clearance) &&
            !doorZones.some((zone) => boxesOverlap(envBox, zone, 0.05)) &&
            !keepOut.some((circle) => circleHitsBox(circle, envBox)) &&
            !envOthers.some((other) => boxesOverlap(envBox, other, other.solid ? spatial.itemGap : envGap));
          if (envValid) {
            finalX = envSeat.x;
            finalZ = envSeat.z;
            finalYaw = envSeat.yaw;
            finalRx = envSeat.rx;
            finalRz = envSeat.rz;
            finalExt = extentOf(asset, finalYaw, variant.scale);
          }
        }
        // 倾斜实体件：碰撞盒按倾斜投影外扩，避免轴向盒比模型小一圈。
        const baseCollider = colliderOf(asset, finalYaw, layers, variant.scale);
        const tilted =
          baseCollider && (finalRx !== 0 || finalRz !== 0)
            ? {
                ...baseCollider,
                size: tiltedColliderSize(
                  {
                    hx: baseCollider.size[0] / 2,
                    hy: baseCollider.size[1] / 2,
                    hz: baseCollider.size[2] / 2,
                  },
                  finalRx,
                  finalRz,
                ),
              }
            : baseCollider;
        const collider = toPlanCollider(tilted);

        props.push({
          id: `prop.${room.index}.${index++}`,
          roomId: room.id,
          kind: asset.kind,
          position: { x: finalX, y: room.baseY ?? 0, z: finalZ },
          yaw: finalYaw,
          params: {
            ...asset.params,
            ...variant.params,
            ...(asset.stack ? { layers, layerHeight: asset.stack.layerHeight } : {}),
            ...(finalRx !== 0 ? { pitch: finalRx } : {}),
            ...(finalRz !== 0 ? { roll: finalRz } : {}),
          },
          footprint: [finalExt.ex * 2, finalExt.ez * 2],
          assetId: asset.id,
          archetypeId: archetype.id,
          ...(collider ? { collider } : {}),
        });

        placed.push({
          minX: finalX - finalExt.ex,
          minZ: finalZ - finalExt.ez,
          maxX: finalX + finalExt.ex,
          maxZ: finalZ + finalExt.ez,
          assetId: asset.id,
          solid: asset.solid,
        });
        (asset.solid ? placedSolid : placedDecor).push(placed[placed.length - 1]);
        // 装饰件不占用掩体覆盖率预算。
        if (!decor) covered += footprintArea;
        uses.set(asset.id, (uses.get(asset.id) ?? 0) + 1);
        globalUses.set(asset.id, (globalUses.get(asset.id) ?? 0) + 1);
        // 同款衰减体现在索引里：落位后刷新该件在本房各槽位的权重，
        // 后续抽取自然滑向其它候选，不需要每次抽取重算 O(候选数) 的权重。
        pools.notePlaced(asset.id, uses.get(asset.id) ?? 1);

        if (group) {
          const theme = themeOf(asset);
          const existing = groups.get(group);
          if (existing) {
            existing.count += 1;
            if (!existing.theme && theme) existing.theme = theme;
          } else {
            groups.set(group, {
              axis: longAxis,
              offset: longAxis === "x" ? seat.z : seat.x,
              x: seat.x,
              z: seat.z,
              count: 1,
              ...(theme ? { theme } : {}),
            });
          }
        }
      }
    }
  }

  return { props, diagnostics: bag.toArray() };
}

/** 主题标签取资产 tags 的第一段（domain，如 logistics / military / municipal）。 */
function themeOf(asset: NormalizedAssetSpec): string | undefined {
  const tag = asset.tags?.[0];
  return tag && tag.length > 0 ? tag : undefined;
}

/** 按主题权重 × 角色亲和抽本房主主题；权重全 0 时均匀取。 */
function pickThemeSpec(specs: readonly ThemeSpec[], role: LayoutRoom["role"], rng: Rng): ThemeSpec {
  const scored = specs.map((spec) => ({
    spec,
    score: Math.max(0, spec.weight ?? 1) * (spec.roleAffinity?.[role] ?? 1),
  }));
  const total = scored.reduce((sum, entry) => sum + entry.score, 0);
  if (total <= 0) return specs[rng.int(0, specs.length - 1)];
  let cursor = rng.next() * total;
  for (const entry of scored) {
    cursor -= entry.score;
    if (cursor <= 0) return entry.spec;
  }
  return scored[scored.length - 1].spec;
}

/**
 * 房级尺寸预筛：扣掉两侧净空后，资产是否可能有任何合法座位。
 *
 * 只判尺寸，不判障碍（那要等实际座位枚举）。作用是砍掉"必然被拒"的候选：
 * 大件在窄屋里被反复抽中、反复全否，是单件平均 190 次抽取的主要来源之一。
 * 取最小缩放变体判断，保证不漏掉"小规格能塞进去"的资产。
 */
function fitAssetsForRoom(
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
function capExcluded(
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
function chooseAsset(request: {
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

interface SeatRequest {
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

function buildSeats(request: SeatRequest): Seat[] {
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

interface ScoreContext {
  readonly room: LayoutRoom;
  readonly affinity: PropAffinity;
  readonly asset: NormalizedAssetSpec;
  readonly center: { x: number; z: number };
  /** 已落位实体掩体桶；实体件只与实体互斥。 */
  readonly placedSolid: readonly PlacedBox[];
  /** 已落位可穿行装饰桶；装饰件只与装饰互斥（实体已在实体桶排除）。 */
  readonly placedDecor: readonly PlacedBox[];
  readonly doorZones: readonly Box[];
  readonly keepOut: readonly AutoKeepOut[];
  readonly groupState?: GroupState;
  readonly spatial: SpatialMetrics;
  /** 槽位角色分区：配套/点缀件向同组宿主主角聚集，缺省不限。 */
  readonly slotRole?: SlotRole;
}

function rankSeats(seats: readonly Seat[], context: ScoreContext): Seat[] {
  const scored: Array<{ seat: Seat; score: number }> = [];
  for (const seat of seats) {
    const score = scoreSeat(seat, context);
    if (score === -Infinity) continue;
    scored.push({ seat, score });
  }
  scored.sort((a, b) => b.score - a.score);
  return scored.map((entry) => entry.seat);
}

function scoreSeat(seat: Seat, context: ScoreContext): number {
  const box: Box = { minX: seat.x - seat.ex, minZ: seat.z - seat.ez, maxX: seat.x + seat.ex, maxZ: seat.z + seat.ez };
  if (!insideRoom(box, context.room, context.asset.clearance)) return -Infinity;
  const decor = !context.asset.solid;
  // 装饰件之间允许轻微贴叠；装饰件仍不得压到实体掩体上。
  // 实体掩体只与其他实体掩体做占地互斥：可穿行装饰不占碰撞空间，不能把掩体挤没。
  const gap = decor ? context.spatial.decorGap : context.spatial.itemGap;
  const others = decor ? context.placedDecor : context.placedSolid;
  for (const other of others) {
    const otherGap = other.solid ? context.spatial.itemGap : gap;
    if (boxesOverlap(box, other, otherGap)) return -Infinity;
  }
  if (context.doorZones.some((zone) => boxesOverlap(box, zone, 0.05))) return -Infinity;
  if (context.keepOut.some((circle) => circleHitsBox(circle, box))) return -Infinity;

  let score = seat.jitter;
  switch (context.affinity) {
    case "wall": {
      const nearCorner = cornerDistance(seat, context.room) < 4 ? 0.35 : 0;
      score += 1.0 + nearCorner + alignedBonus(seat, box, context.room);
      break;
    }
    case "corner":
      score += 1.2;
      break;
    case "center":
      score += 1.0 - Math.hypot(seat.x - context.center.x, seat.z - context.center.z) * 0.05;
      break;
    case "line": {
      const anchor = context.groupState;
      if (anchor) {
        const perp = anchor.axis === "x" ? seat.z : seat.x;
        score += 1.2 - Math.abs(perp - anchor.offset) * 0.4;
      } else {
        score += 1.0;
      }
      break;
    }
    case "cluster": {
      const anchor = context.groupState;
      if (anchor) {
        const distance = Math.hypot(seat.x - anchor.x, seat.z - anchor.z);
        const spread = context.asset.cluster?.spread ?? 3.2;
        if (distance > spread * 1.8) return -Infinity;
        score += 1.2 - distance * 0.15;
      } else {
        score += 1.0;
      }
      break;
    }
    default: {
      const nearest = nearestDistance(seat, decor ? context.placedDecor : context.placedSolid);
      score += 0.5 + Math.min(4, nearest) * 0.18;
      break;
    }
  }

  // 宿主-配套成组：配套/点缀角色挂在同 group 时，向该组首个落位的主角锚点靠拢；
  // 主角位不再二次聚集（锚点本身），无同组锚点时维持原评分。
  const anchor = context.groupState;
  if (anchor && context.slotRole !== "primary") {
    const hostDistance = Math.hypot(seat.x - anchor.x, seat.z - anchor.z);
    const hostReach = context.asset.cluster?.spread ?? 3.2;
    if (hostDistance > hostReach * 1.6) return -Infinity;
    const pull = context.slotRole === "companion" ? 1.1 : 0.65;
    score += pull - hostDistance * 0.28;
  }
  return score;
}

/** 长边顺着墙放：视觉上像“靠墙摆”，比横着顶在墙中间自然。 */
function alignedBonus(seat: Seat, box: Box, room: LayoutRoom): number {
  const horizontalWall = Math.abs(box.minZ - room.min.z) < 0.6 || Math.abs(box.maxZ - room.max.z) < 0.6;
  const verticalWall = Math.abs(box.minX - room.min.x) < 0.6 || Math.abs(box.maxX - room.max.x) < 0.6;
  if (horizontalWall && seat.ex > seat.ez) return 0.25;
  if (verticalWall && seat.ez > seat.ex) return 0.25;
  return 0;
}

function cornerDistance(seat: Seat, room: LayoutRoom): number {
  const xs = [room.min.x, room.max.x];
  const zs = [room.min.z, room.max.z];
  let best = Infinity;
  for (const x of xs) for (const z of zs) best = Math.min(best, Math.hypot(seat.x - x, seat.z - z));
  return best;
}

function nearestDistance(seat: Seat, placed: readonly PlacedBox[]): number {
  let best = Infinity;
  for (const box of placed) {
    const dx = Math.max(box.minX - seat.x, 0, seat.x - box.maxX);
    const dz = Math.max(box.minZ - seat.z, 0, seat.z - box.maxZ);
    best = Math.min(best, Math.hypot(dx, dz));
  }
  return best === Infinity ? 4 : best;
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

function insideRoom(box: Box, room: LayoutRoom, clearance: number): boolean {
  return (
    box.minX >= room.min.x + clearance - EPS &&
    box.minZ >= room.min.z + clearance - EPS &&
    box.maxX <= room.max.x - clearance + EPS &&
    box.maxZ <= room.max.z - clearance + EPS
  );
}

function boxesOverlap(a: Box, b: Box, gap: number): boolean {
  return (
    a.minX < b.maxX + gap &&
    b.minX < a.maxX + gap &&
    a.minZ < b.maxZ + gap &&
    b.minZ < a.maxZ + gap
  );
}

function circleHitsBox(circle: AutoKeepOut, box: Box): boolean {
  const dx = Math.max(box.minX - circle.x, 0, circle.x - box.maxX);
  const dz = Math.max(box.minZ - circle.z, 0, circle.z - box.maxZ);
  return Math.hypot(dx, dz) < circle.radius;
}

/** 门内落点：从门洞往房间内退 `doorPortalDepth` 米，作为通路判定的起点。 */
function doorPortal(room: LayoutRoom, door: LayoutDoor, spatial: SpatialMetrics): { x: number; z: number } {
  if (door.wallAxis === "z") {
    const inward = room.min.x >= door.coord - 0.05 ? 1 : -1;
    return { x: door.coord + inward * spatial.doorPortalDepth, z: door.center.z };
  }
  const inward = room.min.z >= door.coord - 0.05 ? 1 : -1;
  return { x: door.center.x, z: door.coord + inward * spatial.doorPortalDepth };
}

/**
 * 主脊：每道门 → 房心的 L 形通道（两段矩形，宽 `spineWidth`）。
 *
 * 这是“房间不被横穿封死”的结构性保证：只要主脊上不放东西，任意两道门之间、
 * 门与房心之间天然连通，剩下的连通性守卫只需要处理锚点被围死这种局部情况。
 * 用 L 形而不是 AABB，避免门偏离房心时把半个房间划成禁区。
 */
function buildSpineZones(
  room: LayoutRoom,
  doors: readonly LayoutDoor[],
  spineWidth: number,
  spatial: SpatialMetrics,
): Box[] {
  const so = spineWidth / 2;
  const center = { x: (room.min.x + room.max.x) / 2, z: (room.min.z + room.max.z) / 2 };
  const zones: Box[] = [];
  for (const door of doors) {
    const portal = doorPortal(room, door, spatial);
    if (door.wallAxis === "x") {
      zones.push({
        minX: Math.min(portal.x, center.x),
        maxX: Math.max(portal.x, center.x),
        minZ: portal.z - so,
        maxZ: portal.z + so,
      });
      zones.push({
        minX: center.x - so,
        maxX: center.x + so,
        minZ: Math.min(portal.z, center.z),
        maxZ: Math.max(portal.z, center.z),
      });
    } else {
      zones.push({
        minX: portal.x - so,
        maxX: portal.x + so,
        minZ: Math.min(portal.z, center.z),
        maxZ: Math.max(portal.z, center.z),
      });
      zones.push({
        minX: Math.min(portal.x, center.x),
        maxX: Math.max(portal.x, center.x),
        minZ: center.z - so,
        maxZ: center.z + so,
      });
    }
  }
  return zones;
}

/** 门洞缓冲区：从门洞往房间内延伸 depth 的一段走廊，物件不得占用。 */
function buildDoorZones(
  room: LayoutRoom,
  doors: readonly LayoutDoor[],
  depth: number,
  spatial: SpatialMetrics,
): Box[] {
  const zones: Box[] = [];
  for (const door of doors) {
    const halfWidth = door.width / 2 + spatial.doorBufferSide;
    if (door.wallAxis === "z") {
      const towardPositive = room.min.x >= door.coord - 0.05;
      const start = towardPositive ? door.coord : door.coord - depth;
      zones.push({
        minX: Math.min(start, start + depth),
        maxX: Math.max(start, start + depth),
        minZ: door.span[0] - halfWidth,
        maxZ: door.span[1] + halfWidth,
      });
    } else {
      const towardPositive = room.min.z >= door.coord - 0.05;
      const start = towardPositive ? door.coord : door.coord - depth;
      zones.push({
        minX: door.span[0] - halfWidth,
        maxX: door.span[1] + halfWidth,
        minZ: Math.min(start, start + depth),
        maxZ: Math.max(start, start + depth),
      });
    }
  }
  return zones;
}

interface PassageGuard {
  allows(placed: readonly PlacedBox[]): boolean;
}

/**
 * 房间内通路守卫：把“门内落点 + 锚点”当成必须连通的节点集合，
 * 用 0.4m 栅格（玩家半径 0.38）做一次局部 BFS。任何会把这些节点切开的落位都被否决。
 *
 * 这条约束只看占地，不看模型：换资产、加资产都不需要重新证明“房间还能走通”。
 */
function createPassageGuard(
  room: LayoutRoom,
  doors: readonly LayoutDoor[],
  keepOut: readonly AutoKeepOut[],
  spatial: SpatialMetrics,
): PassageGuard | null {
  const width = room.max.x - room.min.x;
  const depth = room.max.z - room.min.z;
  // 比两条错身通道还小的房间没有“通道”可言，守卫退化为无意义。
  if (width < spatial.passingGap * 2 || depth < spatial.passingGap * 2) return null;

  const cols = Math.max(1, Math.ceil(width / spatial.guardCell));
  const rows = Math.max(1, Math.ceil(depth / spatial.guardCell));
  const minX = room.min.x;
  const minZ = room.min.z;
  const base = new Uint8Array(cols * rows);
  for (let row = 0; row < rows; row++) {
    for (let col = 0; col < cols; col++) {
      const x = minX + (col + 0.5) * spatial.guardCell;
      const z = minZ + (row + 0.5) * spatial.guardCell;
      const inside =
        x > minX + spatial.guardWallInset &&
        x < room.max.x - spatial.guardWallInset &&
        z > minZ + spatial.guardWallInset &&
        z < room.max.z - spatial.guardWallInset;
      base[row * cols + col] = inside ? 0 : 1;
    }
  }

  const required: Array<{ x: number; z: number }> = [];
  for (const door of doors) {
    required.push(doorPortal(room, door, spatial));
  }
  for (const circle of keepOut) {
    if (circle.x > room.min.x && circle.x < room.max.x && circle.z > room.min.z && circle.z < room.max.z) {
      required.push({ x: circle.x, z: circle.z });
    }
  }
  if (required.length < 2) return null;

  const indexOfCell = (x: number, z: number): number => {
    const col = Math.floor((x - minX) / spatial.guardCell);
    const row = Math.floor((z - minZ) / spatial.guardCell);
    if (col < 0 || col >= cols || row < 0 || row >= rows) return -1;
    return row * cols + col;
  };

  const nearestFree = (mask: Uint8Array, x: number, z: number): number => {
    const origin = indexOfCell(x, z);
    if (origin < 0) return -1;
    if (mask[origin] === 0) return origin;
    const baseCol = origin % cols;
    const baseRow = Math.floor(origin / cols);
    for (let ring = 1; ring <= 3; ring++) {
      for (let dz = -ring; dz <= ring; dz++) {
        for (let dx = -ring; dx <= ring; dx++) {
          if (Math.abs(dx) !== ring && Math.abs(dz) !== ring) continue;
          const col = baseCol + dx;
          const row = baseRow + dz;
          if (col < 0 || col >= cols || row < 0 || row >= rows) continue;
          const index = row * cols + col;
          if (mask[index] === 0) return index;
        }
      }
    }
    return -1;
  };

  const mask = new Uint8Array(cols * rows);
  const visited = new Uint8Array(cols * rows);
  const queue = new Int32Array(cols * rows);

  return {
    allows(placedBoxes) {
      mask.set(base);
      for (const box of placedBoxes) {
        if (!box.solid) continue;
        const colFrom = Math.max(0, Math.floor((box.minX - spatial.guardRadius - minX) / spatial.guardCell));
        const colTo = Math.min(cols - 1, Math.floor((box.maxX + spatial.guardRadius - minX) / spatial.guardCell));
        const rowFrom = Math.max(0, Math.floor((box.minZ - spatial.guardRadius - minZ) / spatial.guardCell));
        const rowTo = Math.min(rows - 1, Math.floor((box.maxZ + spatial.guardRadius - minZ) / spatial.guardCell));
        for (let row = rowFrom; row <= rowTo; row++) {
          for (let col = colFrom; col <= colTo; col++) mask[row * cols + col] = 1;
        }
      }

      const start = nearestFree(mask, required[0].x, required[0].z);
      if (start < 0) return false;
      visited.fill(0);
      let head = 0;
      let tail = 0;
      queue[tail++] = start;
      visited[start] = 1;
      while (head < tail) {
        const index = queue[head++];
        const col = index % cols;
        const row = Math.floor(index / cols);
        if (col > 0 && !visited[index - 1] && !mask[index - 1]) {
          visited[index - 1] = 1;
          queue[tail++] = index - 1;
        }
        if (col < cols - 1 && !visited[index + 1] && !mask[index + 1]) {
          visited[index + 1] = 1;
          queue[tail++] = index + 1;
        }
        if (row > 0 && !visited[index - cols] && !mask[index - cols]) {
          visited[index - cols] = 1;
          queue[tail++] = index - cols;
        }
        if (row < rows - 1 && !visited[index + cols] && !mask[index + cols]) {
          visited[index + cols] = 1;
          queue[tail++] = index + cols;
        }
      }

      for (const point of required) {
        const target = nearestFree(mask, point.x, point.z);
        if (target < 0 || !visited[target]) return false;
      }
      return true;
    },
  };
}

function clamp(value: number, min: number, max: number): number {
  return Math.min(max, Math.max(min, value));
}

/** 元组 → 计划里的 Vec3 对象形状（ScenePlan 的碰撞盒约定）。 */
function toPlanCollider(collider: ReturnType<typeof colliderOf>): LayoutProp["collider"] | undefined {
  if (!collider) return undefined;
  return {
    size: { x: collider.size[0], y: collider.size[1], z: collider.size[2] },
    ...(collider.offset
      ? { offset: { x: collider.offset[0], y: collider.offset[1], z: collider.offset[2] } }
      : {}),
  };
}

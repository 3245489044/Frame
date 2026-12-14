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
 *
 * 分层：候选池/选件见 `autoplace/pool.ts`，座位枚举见 `autoplace/seats.ts`，
 * 评分排序见 `autoplace/score.ts`，禁区分区/通路守卫见 `autoplace/zones.ts`，
 * 几何谓词见 `autoplace/geometry.ts`，碰撞盒适配见 `autoplace/collider.ts`。
 */

import { DiagnosticBag, type Diagnostic, type Rng } from "scene-framework";

import { globalCapOf, useCapOf } from "./autoplace/caps.js";
import { pickThemeSpec, themeOf } from "./autoplace/theme.js";

import {
  areaOf,
  colliderOf,
  createAssetPoolCache,
  extentOf,
  groupAssetsByClass,
} from "../assignment/assets.js";
import type { NormalizedAssetSpec, NormalizedVariantSpec } from "../assignment/assets.js";
import type { RoomArchetype } from "../assignment/archetype.js";
import { DEFAULT_MAX_COVERAGE, pickArchetype, resolveSlots } from "../assignment/archetype.js";
import { sampleEnvelopeSeat } from "../assignment/formation.js";
import { tiltedColliderSize } from "../geo/aabb.js";
import { deriveSpatialMetrics, type SpatialPolicy } from "../geo/spatial.js";
import { LayoutDiagnosticCode } from "../diagnostics.js";
import { collectThemeSpecs, companionsOf, type ThemeCatalog } from "../assignment/theme.js";
import type { LayoutDoor, LayoutProp, LayoutRoom } from "../plan.js";
import type { NormalizedPurpose } from "../assignment/purpose.js";

import { fitAssetsForRoom, capExcluded, chooseAsset } from "./autoplace/pool.js";
import { buildSeats } from "./autoplace/seats.js";
import { rankSeats } from "./autoplace/score.js";
import { buildDoorZones, buildSpineZones, createPassageGuard } from "./autoplace/zones.js";
import { insideRoom, circleHitsBox } from "./autoplace/geometry.js";
import { rectsOverlap } from "../geo/rect.js";
import { DOOR_ZONE_EPS } from "./autoplace/constants.js";
import { toPlanCollider } from "./autoplace/collider.js";
import type {
  AutoKeepOut,
  Box,
  GroupState,
  PlacedBox,
  Seat,
} from "./autoplace/types.js";

// 公开契约再暴露，保持包根桶导出名不变。
export type { AutoKeepOut, Box, GroupState, PlacedBox, Seat } from "./autoplace/types.js";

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
            !doorZones.some((zone) => rectsOverlap(envBox, zone, DOOR_ZONE_EPS)) &&
            !keepOut.some((circle) => circleHitsBox(circle, envBox)) &&
            !envOthers.some((other) => rectsOverlap(envBox, other, other.solid ? spatial.itemGap : envGap));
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

/**
 * 自动排布分支：锚点先落地，再让资产目录按骨架槽位填充并避让锚点；
 * 同时负责门/开口通路合并、楼梯井禁区与物件占地采样。
 */
import { DiagnosticBag } from "scene-framework";
import { makeBaseYaw, placeAnchors, type AnchorPlacement } from "./anchors.js";
import { planAutoProps } from "./autoplace.js";
import { isQuarterTurn } from "../modular/frame.js";
import { createLayoutStreams } from "../util/streams.js";
import type { AutoLayoutSpec, NormalizedContentProgram, NormalizedLayoutConfig } from "../config.js";
import type { NormalizedPurpose } from "../assignment/purpose.js";
import {
  ANCHOR_RADIUS_ENTRY_EXIT,
  ANCHOR_RADIUS_OTHER,
  GATE_ANCHOR_DEFAULT_DEPTH,
  STAIR_WELL_RADIUS_PAD,
} from "./autoplace/constants.js";
import type {
  LayoutAnchor,
  LayoutDoor,
  LayoutOpening,
  LayoutProp,
  LayoutRoom,
  LayoutZone,
} from "../plan.js";
import type { SampleBox } from "./sampling.js";

export interface AutoPlacement extends AnchorPlacement {
  readonly props: readonly LayoutProp[];
}

/**
 * program 的密度是**乘**在全局密度上的：主仓 2.2 × 全图 2.0 = 4.4，值班间 0.9 × 2.0 = 1.8。
 * 没写 densityScale 的房间不进表（等价于 ×1）。
 */
export function densityById(
  programs: ReadonlyMap<string, NormalizedContentProgram>,
  scale: ReadonlyMap<string, number> = new Map(),
): ReadonlyMap<string, number> {
  const map = new Map<string, number>();
  for (const [roomId, program] of programs) {
    if (program.densityScale !== undefined && program.densityScale > 0) map.set(roomId, program.densityScale);
  }
  // 区域倍率乘在上面：区域说 0.6、program 说 2.2，实得 1.32。
  for (const [roomId, factor] of scale) {
    if (!(factor > 0)) continue;
    map.set(roomId, (map.get(roomId) ?? 1) * factor);
  }
  return map;
}

/**
 * 自动排布分支：锚点先落地（它们是内容语义），再让资产目录按骨架槽位填充并避让锚点。
 * 顺序反过来会让“搜刮点落进箱子里”变成必须先删物件的补丁。
 */
export function runAutoLayout(
  rooms: readonly LayoutRoom[],
  doors: readonly LayoutDoor[],
  config: NormalizedLayoutConfig,
  spec: Required<AutoLayoutSpec>,
  streams: ReturnType<typeof createLayoutStreams>,
  openings: readonly LayoutOpening[] = [],
  programs: ReadonlyMap<string, NormalizedContentProgram> = new Map(),
  /** 区域规则给出的逐房密度倍率（乘在 program/全局密度上）；缺省无。 */
  propScaleById: ReadonlyMap<string, number> = new Map(),
  /** 区域规则给出的逐房锚点配额倍率；缺省无。 */
  anchorScaleById: ReadonlyMap<string, number> = new Map(),
  /** 区域内的占位块（楼梯井等），自动排布视为禁区。 */
  stairBoxes: readonly SampleBox[] = [],
  /** 逐房用途身份；缺省不启用用途分层。 */
  purposeById: ReadonlyMap<string, NormalizedPurpose> = new Map(),
): AutoPlacement {
  const bag = new DiagnosticBag();
  // 对外开口（外立面洞口）也是门：它同门一样是"必须保持贯通的通路"。
  // 不并进来时，物件会直接把洞口堵死——实测 12 种子里有 1–2 张图整栋楼从场院进不去
  // （autoplace 只避让 doors，从不知道 openings 的存在）。
  const passageDoors: LayoutDoor[] = openings
    .filter((opening) => opening.b === null)
    .map((opening) => ({
      id: opening.id,
      index: opening.index,
      a: opening.a,
      b: opening.a,
      wallAxis: opening.wallAxis,
      coord: opening.coord,
      center:
        opening.wallAxis === "x"
          ? { x: (opening.span[0] + opening.span[1]) / 2, y: 0, z: opening.coord }
          : { x: opening.coord, y: 0, z: (opening.span[0] + opening.span[1]) / 2 },
      width: opening.width,
      span: opening.span,
    }));
  const allDoors: readonly LayoutDoor[] = [...doors, ...passageDoors];
  const anchorPlacement = placeAnchors(
    rooms,
    allDoors,
    config,
    { loot: streams.loot, spawn: streams.spawn },
    makeBaseYaw(rooms, allDoors),
    stairBoxes,
    programs,
    anchorScaleById,
  );
  bag.merge(anchorPlacement.diagnostics);

  const keepOut = anchorPlacement.anchors.map((anchor) => ({
    x: anchor.position.x,
    z: anchor.position.z,
    radius: anchor.kind === "entry" || anchor.kind === "exit" ? ANCHOR_RADIUS_ENTRY_EXIT : ANCHOR_RADIUS_OTHER,
  }));
  // 楼梯井：用一个圆覆盖整个井矩形（自动排布只认圆禁区），宁可稍微大一圈，
  // 也不能让货架压在踏步上——那会同时挡住上行路线。
  for (const box of stairBoxes) {
    const cx = (box.minX + box.maxX) / 2;
    const cz = (box.minZ + box.maxZ) / 2;
    const radius = Math.hypot(box.maxX - box.minX, box.maxZ - box.minZ) / 2 + STAIR_WELL_RADIUS_PAD;
    keepOut.push({ x: cx, z: cz, radius });
  }

  const placement = planAutoProps({
    rooms,
    doors: allDoors,
    assets: config.assets,
    archetypes: config.archetypes,
    themes: config.themes,
    rng: streams.decor,
    densityScale: spec.densityScale,
    densityById: densityById(programs, propScaleById),
    maxCoverage: spec.maxCoverage,
    decorDensityScale: spec.decorDensityScale,
    doorBufferDepth: spec.doorBufferDepth,
    spineWidth: spec.spineWidth,
    spatial: spec.spatial,
    keepOut,
    purposeById,
  });
  bag.merge(placement.diagnostics);

  return { props: placement.props, anchors: anchorPlacement.anchors, diagnostics: bag.toArray() };
}

/** 物件占地 → 采样禁区；footprint 优先（自动排布必填），否则退回碰撞盒平面尺寸。 */
export function propFootprints(props: readonly LayoutProp[]): SampleBox[] {
  const boxes: SampleBox[] = [];
  for (const prop of props) {
    if (prop.footprint) {
      // footprint 已经是世界轴向的占地（[沿 x, 沿 z]），不要再按 yaw 换轴。
      const [sizeX, sizeZ] = prop.footprint;
      const halfX = sizeX / 2;
      const halfZ = sizeZ / 2;
      boxes.push({
        minX: prop.position.x - halfX,
        maxX: prop.position.x + halfX,
        minZ: prop.position.z - halfZ,
        maxZ: prop.position.z + halfZ,
      });
      continue;
    }
    if (!prop.collider) continue;
    // 退回碰撞盒时，碰撞盒是局部轴向，需要按 yaw 换轴。
    const quarterTurn = isQuarterTurn(prop.yaw);
    const halfX = (quarterTurn ? prop.collider.size.z : prop.collider.size.x) / 2;
    const halfZ = (quarterTurn ? prop.collider.size.x : prop.collider.size.z) / 2;
    boxes.push({
      minX: prop.position.x - halfX,
      maxX: prop.position.x + halfX,
      minZ: prop.position.z - halfZ,
      maxZ: prop.position.z + halfZ,
    });
  }
  return boxes;
}

/**
 * 入口/撤离锚点从房间中心挪到场地大门口（`zone.anchors: "gates"`）。
 *
 * 落点用**出入口房间朝外的那条边**向外偏 `siteDepth`（落在建筑外侧的场院里），
 * 切向用大门中线（= 房间中线），所以锚点正对着大门、且与产品侧围墙大门坐标一致。
 * 不能直接用 `zone.gates.center` 的法向坐标：那是以网格边界为准的场地线，
 * 房间离网格边界很远时会落到地图外（实测 spawn 距围墙 80m，BFS 从野外起算）。
 * 只换位置，不换语义：kind 仍为 entry/exit，产品侧 player.start / extraction 映射不变；
 * `roomId` 留空，校验侧对这两个锚点跳过"必须在房内"。
 */
export function gateAnchors(
  anchors: readonly LayoutAnchor[],
  zone: LayoutZone,
  rooms: readonly LayoutRoom[],
  siteDepth: number,
): readonly LayoutAnchor[] {
  const entry = rooms.find((room) => room.role === "entry");
  const exit = rooms.find((room) => room.role === "exit");
  const gateList: LayoutAnchor[] = zone.gates.map((gate) => {
    const kind: LayoutAnchor["kind"] = gate.id === "gate-entry" ? "entry" : "exit";
    const room = kind === "entry" ? entry : exit;
    const position = { x: gate.center.x, y: 0, z: gate.center.z };
    const depth = siteDepth > 0 ? siteDepth : GATE_ANCHOR_DEFAULT_DEPTH;
    let yaw = 0;
    switch (gate.side) {
      case "west":
        position.x = (room ? room.min.x : gate.center.x) - depth;
        yaw = Math.PI / 2;
        break;
      case "east":
        position.x = (room ? room.max.x : gate.center.x) + depth;
        yaw = -Math.PI / 2;
        break;
      case "north":
        position.z = (room ? room.min.z : gate.center.z) - depth;
        break;
      default:
        position.z = (room ? room.max.z : gate.center.z) + depth;
        yaw = Math.PI;
        break;
    }
    return { id: kind, kind, roomId: "", position, yaw, params: { role: kind, gate: gate.id } };
  });
  return [...gateList, ...anchors.filter((anchor) => anchor.kind !== "entry" && anchor.kind !== "exit")];
}

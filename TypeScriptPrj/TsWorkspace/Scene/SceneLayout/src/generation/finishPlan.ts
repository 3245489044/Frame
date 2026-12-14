/**
 * 收尾编排：结构产物 → 内容程序/用途 → 内容区域 → 物件排布 → 锚点 → 大门外移 → 摘要/复检。
 *
 * 退化路径与簇群路径共用本收尾链。阶段经内核上下文黑板读写产物，由 `Pipeline`
 * 按依赖拓扑调度；阶段顺序即随机消耗顺序，与拆分前逐位一致。本文件只做编排装配，
 * 具体抽取/避让/打分仍在各自领域模块。
 */

import { DiagnosticBag } from "scene-framework";

import {
  BagDiagnosticPort,
  ContextImpl,
  Pipeline,
  type ContextMap,
  type EngineStage,
  type GenerationContext,
} from "../engine/index.js";
import { makeBaseYaw, placeAnchors, type AnchorPlacement } from "./anchors.js";
import type { NormalizedContentProgram, NormalizedLayoutConfig } from "../config.js";
import { neighborMapOf } from "../doors/relations.js";
import {
  contentDigestOf,
  structureDigest,
  type LayoutCluster,
  type LayoutDoor,
  type LayoutFloorInfo,
  type LayoutGridInfo,
  type LayoutGroup,
  type LayoutOpening,
  type LayoutPlan,
  type LayoutProp,
  type LayoutRoom,
  type LayoutStair,
  type LayoutWall,
  type LayoutZone,
} from "../plan.js";
import type { SampleBox } from "./sampling.js";
import { assignContentPrograms, programLabelsOf, type ProgramAssignment } from "../assignment/programs.js";
import { assignPurposes, type PurposeAssignment } from "../assignment/purposeAssign.js";
import { buildRegionIndex, selectContentRegions, type ContentRegionSelection } from "./regions.js";
import { gateAnchors, propFootprints, runAutoLayout, type AutoPlacement } from "./autolayout.js";
import type { LayoutStreams } from "../util/streams.js";
import { pickTemplate, placeScatterProps, placeTemplateProps } from "./template.js";
import { validateLayout } from "../validation/validate.js";

/** 簇群路径预先定好的结构产物；退化路径不传，由收尾链现抽。 */
export interface PlanParts {
  readonly groups: readonly LayoutGroup[];
  readonly openings: readonly LayoutOpening[];
  readonly zone: LayoutZone;
  /** clusters 里已经定好的房间→program；缺省（退化路径）时在收尾链里现抽。 */
  readonly programs?: ProgramAssignment;
  /** clusters 里已经定好的房间→purpose；缺省（退化路径）时在收尾链里现抽。 */
  readonly purposes?: PurposeAssignment;
  /** 楼层清单与层间楼梯；单层不传。 */
  readonly floors?: readonly LayoutFloorInfo[];
  readonly stairs?: readonly LayoutStair[];
  /** 空间区块一等实体；退化路径不传。 */
  readonly clusters?: readonly LayoutCluster[];
  /** @deprecated 兼容旧名：等同 `clusters`。 */
  readonly buildings?: readonly LayoutCluster[];
}

/** 收尾链上下文产物表：key 即阶段产物边界，类型由布局域声明。 */
interface LayoutFinishKeys extends ContextMap {
  config: NormalizedLayoutConfig;
  grid: LayoutGridInfo;
  streams: LayoutStreams;
  parts: PlanParts | undefined;
  rooms: readonly LayoutRoom[];
  doors: readonly LayoutDoor[];
  walls: readonly LayoutWall[];

  programAssign: ProgramAssignment;
  purposeAssign: PurposeAssignment;
  workRooms: readonly LayoutRoom[];
  purposeRooms: readonly LayoutRoom[];
  contentSelection: ContentRegionSelection;
  contentRooms: readonly LayoutRoom[];
  stairBoxes: readonly SampleBox[];
  autoPlacement: AutoPlacement | null;
  finalRooms: LayoutRoom[];
  props: readonly LayoutProp[];
  anchorPlacement: AnchorPlacement;
}

type FinishCtx = GenerationContext<LayoutFinishKeys>;

/** 阶段 1：内容程序分配；簇群路径已定时直接复用，不重抽。 */
const assignProgram: EngineStage<LayoutFinishKeys> = {
  id: "finish/program",
  run(ctx) {
    const rooms = ctx.get("rooms")!;
    const config = ctx.get("config")!;
    const streams = ctx.get("streams")!;
    const parts = ctx.get("parts");
    const programAssign =
      parts?.programs ?? assignContentPrograms(rooms, config.contentPrograms, streams.random);
    ctx.set("programAssign", programAssign);
    ctx.set("workRooms", programAssign.rooms);
  },
};

/** 阶段 2：用途身份分配；与 program 同一条派生流、同一批房间。 */
const assignPurpose: EngineStage<LayoutFinishKeys> = {
  id: "finish/purpose",
  after: ["finish/program"],
  run(ctx) {
    const workRooms = ctx.get("workRooms")!;
    const config = ctx.get("config")!;
    const streams = ctx.get("streams")!;
    const doors = ctx.get("doors")!;
    const parts = ctx.get("parts");
    const purposeAssign =
      parts?.purposes ?? assignPurposes(workRooms, config.purposes, streams.random, neighborMapOf(doors));
    ctx.set("purposeAssign", purposeAssign);
    ctx.set("purposeRooms", purposeAssign.rooms);
  },
};

/** 阶段 3：内容区域划分；楼梯井/电梯井作为内容禁区。 */
const assignRegions: EngineStage<LayoutFinishKeys> = {
  id: "finish/regions",
  after: ["finish/purpose"],
  run(ctx) {
    const workRooms = ctx.get("workRooms")!;
    const walls = ctx.get("walls")!;
    const doors = ctx.get("doors")!;
    const parts = ctx.get("parts");
    const grid = ctx.get("grid")!;
    const config = ctx.get("config")!;
    const programAssign = ctx.get("programAssign")!;

    const regionIndex = buildRegionIndex({
      rooms: workRooms,
      walls,
      doors,
      stairs: parts?.stairs,
      floors: parts?.floors,
      cell: grid.cell,
    });
    const programIdOf = (roomId: string): string | undefined =>
      (programAssign.byRoom.get(roomId) as NormalizedContentProgram | undefined)?.id;
    const contentSelection = selectContentRegions(regionIndex, config.contentRegions, programIdOf);
    const purposeRooms = ctx.get("purposeRooms")!;
    const contentRooms = purposeRooms.filter((room) =>
      contentSelection.regions.some((region) => region.roomId === room.id),
    );
    const stairBoxes = contentSelection.regions.flatMap((region) => region.blockers);
    ctx.set("contentSelection", contentSelection);
    ctx.set("contentRooms", contentRooms);
    ctx.set("stairBoxes", stairBoxes);
  },
};

/** 阶段 4：物件排布（自动排布，或模板件 + 散件）。 */
const placeContent: EngineStage<LayoutFinishKeys> = {
  id: "finish/placement",
  after: ["finish/regions"],
  run(ctx) {
    const contentRooms = ctx.get("contentRooms")!;
    const doors = ctx.get("doors")!;
    const config = ctx.get("config")!;
    const streams = ctx.get("streams")!;
    const parts = ctx.get("parts");
    const programAssign = ctx.get("programAssign")!;
    const purposeAssign = ctx.get("purposeAssign")!;
    const contentSelection = ctx.get("contentSelection")!;
    const stairBoxes = ctx.get("stairBoxes")!;
    const purposeRooms = ctx.get("purposeRooms")!;
    const workRooms = ctx.get("workRooms")!;

    const autoSpec = config.autoLayout?.enabled ? config.autoLayout : null;
    const useAuto = Boolean(autoSpec && config.assets.length > 0);
    const autoPlacement =
      autoSpec && useAuto
        ? runAutoLayout(
            contentRooms,
            doors,
            config,
            autoSpec,
            streams,
            parts?.openings ?? [],
            programAssign.byRoom,
            contentSelection.propScaleById,
            contentSelection.anchorScaleById,
            stairBoxes,
            purposeAssign.byRoom,
          )
        : null;

    let finalRooms: LayoutRoom[] = [...purposeRooms];
    let props: readonly LayoutProp[] = autoPlacement?.props ?? [];

    if (!useAuto) {
      const templateByRoom = new Map<string, NonNullable<ReturnType<typeof pickTemplate>>>();
      for (const room of contentRooms) {
        const template = pickTemplate(config.templates, room.role, room.grid, streams.templates);
        if (template) templateByRoom.set(room.id, template);
      }
      finalRooms = workRooms.map((room) => {
        const template = templateByRoom.get(room.id);
        return template ? { ...room, templateId: template.id } : room;
      });

      const collected: LayoutProp[] = [];
      for (const room of contentRooms) {
        const template = templateByRoom.get(room.id);
        if (!template) continue;
        const placed = placeTemplateProps(room, template, doors, streams.decor);
        collected.push(...placed.props);
        ctx.diagnostics().merge(placed.diagnostics);
      }
      const scatter = placeScatterProps(contentRooms, config.decor, doors, streams.decor);
      collected.push(...scatter.props);
      ctx.diagnostics().merge(scatter.diagnostics);
      props = collected;
    }

    ctx.set("autoPlacement", autoPlacement);
    ctx.set("finalRooms", finalRooms);
    ctx.set("props", props);
  },
};

/** 阶段 5：锚点；自动排布已带锚点时复用，否则按房间采样。 */
const placeAnchor: EngineStage<LayoutFinishKeys> = {
  id: "finish/anchors",
  after: ["finish/placement"],
  run(ctx) {
    const autoPlacement = ctx.get("autoPlacement")!;
    const contentRooms = ctx.get("contentRooms")!;
    const doors = ctx.get("doors")!;
    const config = ctx.get("config")!;
    const streams = ctx.get("streams")!;
    const props = ctx.get("props")!;
    const stairBoxes = ctx.get("stairBoxes")!;
    const programAssign = ctx.get("programAssign")!;
    const contentSelection = ctx.get("contentSelection")!;

    let anchorPlacement: AnchorPlacement;
    if (autoPlacement) {
      anchorPlacement = { anchors: autoPlacement.anchors, diagnostics: autoPlacement.diagnostics };
    } else {
      anchorPlacement = placeAnchors(
        contentRooms,
        doors,
        config,
        { loot: streams.loot, spawn: streams.spawn },
        makeBaseYaw(contentRooms, doors),
        [...propFootprints(props), ...stairBoxes],
        programAssign.byRoom,
        contentSelection.anchorScaleById,
      );
    }
    ctx.diagnostics().merge(anchorPlacement.diagnostics);
    ctx.set("anchorPlacement", anchorPlacement);
  },
};

/** 阶段 6：入口/撤离落在门外场院（`zone.anchors: "gates"`）。 */
const gateAnchor: EngineStage<LayoutFinishKeys> = {
  id: "finish/gates",
  after: ["finish/anchors"],
  run(ctx) {
    const parts = ctx.get("parts");
    const config = ctx.get("config")!;
    if (parts && config.zone?.anchors === "gates") {
      const anchorPlacement = ctx.get("anchorPlacement")!;
      ctx.set("anchorPlacement", {
        anchors: gateAnchors(anchorPlacement.anchors, parts.zone, ctx.get("finalRooms")!, config.zone?.siteDepth ?? 4),
        diagnostics: anchorPlacement.diagnostics,
      });
    }
  },
};

/** 收尾链阶段定义；拓扑序即随机消耗顺序，不可调换依赖。 */
const FINISH_STAGES: readonly EngineStage<LayoutFinishKeys>[] = [
  assignProgram,
  assignPurpose,
  assignRegions,
  placeContent,
  placeAnchor,
  gateAnchor,
];

/** 阶段 7：双摘要、标签、计划拼装与复检（读黑板，产出最终计划）。 */
function assemble(ctx: FinishCtx): LayoutPlan {
  const finalRooms = ctx.get("finalRooms")!;
  const doors = ctx.get("doors")!;
  const walls = ctx.get("walls")!;
  const props = ctx.get("props")!;
  const anchorPlacement = ctx.get("anchorPlacement")!;
  const parts = ctx.get("parts");
  const config = ctx.get("config")!;
  const grid = ctx.get("grid")!;
  const programAssign = ctx.get("programAssign")!;
  const purposeAssign = ctx.get("purposeAssign")!;

  const digest = structureDigest(finalRooms, doors, walls, parts);
  const contentDigest = contentDigestOf(props, anchorPlacement.anchors);
  const programs = programLabelsOf(config.contentPrograms, programAssign.byRoom);
  const purposeLabels: Record<string, string> | undefined =
    purposeAssign.byRoom.size > 0
      ? Object.fromEntries([...purposeAssign.byRoom].map(([roomId, purpose]) => [roomId, purpose.id]))
      : undefined;

  const provisional: LayoutPlan = {
    seed: String(config.seed),
    digest,
    contentDigest,
    config,
    grid,
    rooms: finalRooms,
    doors,
    walls,
    props,
    anchors: anchorPlacement.anchors,
    diagnostics: ctx.diagnostics().toArray(),
    ...(parts ? { groups: parts.groups, openings: parts.openings, zone: parts.zone } : {}),
    ...(parts?.clusters && parts.clusters.length > 0
      ? { clusters: parts.clusters, buildings: parts.clusters }
      : {}),
    ...(parts?.floors && parts.floors.length > 1 ? { floors: parts.floors } : {}),
    ...(parts?.stairs && parts.stairs.length > 0 ? { stairs: parts.stairs } : {}),
    ...(programs ? { programs } : {}),
    ...(purposeLabels ? { purposes: purposeLabels } : {}),
  };

  const validation = validateLayout(provisional);
  return { ...provisional, diagnostics: [...provisional.diagnostics, ...validation] };
}

/**
 * 执行收尾链并产出最终计划。签名与拆分前的 `finishPlan` 等价，供两条生成路径共用。
 */
export function finishPlan(
  config: NormalizedLayoutConfig,
  grid: LayoutGridInfo,
  streams: LayoutStreams,
  rooms: readonly LayoutRoom[],
  doors: readonly LayoutDoor[],
  walls: readonly LayoutWall[],
  parts: PlanParts | undefined,
  bag: DiagnosticBag,
): LayoutPlan {
  const ctx = new ContextImpl<LayoutFinishKeys>(new BagDiagnosticPort(bag), undefined);
  ctx.set("config", config);
  ctx.set("grid", grid);
  ctx.set("streams", streams);
  ctx.set("parts", parts);
  ctx.set("rooms", rooms);
  ctx.set("doors", doors);
  ctx.set("walls", walls);

  const pipeline = new Pipeline<LayoutFinishKeys>();
  for (const stage of FINISH_STAGES) pipeline.register(stage);
  pipeline.run(ctx);

  return assemble(ctx);
}

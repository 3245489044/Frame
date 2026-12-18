/**
 * 室内分层摆场（地面层 / 天花层 / 墙面层）通用内核。
 *
 * 与家具层不共用预算：每层各有密度上限，按房间净空收边。
 * 内核只认注入的端口（件册查询、局部坐标换算、层高表、朝向包围盒），不认具体壳类型 / 件库 / 用途词表。
 */

import type { RectBounds } from '../geometry/placement/clearance.js';

export type FurnishingLayerKind = 'floor' | 'fixture' | 'wall';

export interface LayeredPiece {
  readonly triangles: number;
  readonly height: number;
  readonly size: readonly number[];
}

export interface LayeredRoomInput {
  readonly id: string;
  readonly program: string;
  readonly rect: RectBounds;
  /** 房间主功能带（由调用方按门位 / 通行带归属预计算）。 */
  readonly zone: string;
  readonly baseY?: number;
  readonly ceilingY?: number;
}

export interface LayeredShellInput {
  readonly lotId: string;
  readonly frame: unknown;
  readonly yaw: number;
  readonly baseY: number;
  readonly ceilingY: number;
  /** 密封房间才铺覆面 / 挂灯 / 贴墙面痕迹；敞开或半敞开壳不铺。 */
  readonly sealed: boolean;
  readonly rooms: readonly LayeredRoomInput[];
}

export interface LayeredProgramRule {
  readonly cover?: string;
  readonly runner?: string;
  readonly lamp?: string;
  readonly wallTrace?: string;
}

export interface LayeredPieceGroups {
  readonly floor?: { readonly cover?: string; readonly runner?: string };
  readonly ceiling?: { readonly lamp?: string };
  readonly wall?: { readonly trace?: string };
  readonly byProgram?: Readonly<Record<string, LayeredProgramRule>>;
}

export interface LayeredFurnishingOptions {
  readonly seed?: string;
  readonly maxTriangles?: number;
  readonly maxCoversPerRoom?: number;
  readonly floorCovers?: boolean;
  readonly focus?: ReadonlyMap<string, { readonly x: number; readonly z: number }>;
  readonly layers?: LayeredPieceGroups;
}

export interface LayeredFurnishingPlacement {
  readonly modelId: string;
  readonly roomId: string;
  readonly room: string;
  readonly program: string;
  readonly layer: FurnishingLayerKind;
  readonly x: number;
  readonly z: number;
  readonly y: number;
  readonly yaw: number;
  readonly footprint: readonly [number, number];
  readonly height: number;
  readonly triangles: number;
  readonly follow?: { readonly drift: number; readonly slack: number };
  readonly zone?: string;
}

export interface LayerFurnishingThresholds {
  readonly rugInset: number;
  readonly rugMin: number;
  readonly lampClearance: number;
}

export const DEFAULT_LAYER_FURNISHING_THRESHOLDS: LayerFurnishingThresholds = {
  rugInset: 0.45,
  rugMin: 0.9,
  lampClearance: 2.1,
};

export interface LayerFurnishingPorts {
  readonly pieceOf: (modelId: string) => LayeredPiece;
  readonly hasPart: (modelId: string) => boolean;
  readonly toLocal: (frame: unknown, world: { readonly x: number; readonly z: number }) => { readonly u: number; readonly v: number };
  readonly toWorld: (frame: unknown, local: { readonly u: number; readonly v: number }) => { readonly x: number; readonly z: number };
  readonly footprintAtYaw: (nominal: readonly [number, number], yaw: number) => readonly [number, number];
  readonly layerY: (layer: 'rug' | 'deck', baseY: number) => number;
  /** 房间用途规范化（如 slum_house → slum-house）；未登记返回原值。 */
  readonly normalizeProgram: (program: string) => string;
  readonly thresholds?: LayerFurnishingThresholds;
}

function clampValue(value: number, min: number, max: number): number {
  return Math.min(max, Math.max(min, value));
}

function focalPointOf(
  rect: RectBounds,
  focus: { readonly x: number; readonly z: number } | undefined,
  shell: LayeredShellInput,
  cover: { readonly w: number; readonly d: number } | undefined,
  inset: number,
  ports: LayerFurnishingPorts,
): { u: number; v: number } {
  const cu = (rect.u0 + rect.u1) / 2;
  const cv = (rect.v0 + rect.v1) / 2;
  if (!focus) return { u: cu, v: cv };
  const local = ports.toLocal(shell.frame, focus);
  const halfU = inset + (cover ? cover.w / 2 : 0);
  const halfV = inset + (cover ? cover.d / 2 : 0);
  return {
    u: clampValue(local.u, rect.u0 + halfU, rect.u1 - halfU),
    v: clampValue(local.v, rect.v0 + halfV, rect.v1 - halfV),
  };
}

function coverFor(rect: RectBounds, maxEdge: number, inset: number, minEdge: number): { w: number; d: number; yawLocal: number } | null {
  const roomW = rect.u1 - rect.u0;
  const roomD = rect.v1 - rect.v0;
  const longAlongU = roomW >= roomD;
  const longLen = longAlongU ? roomW : roomD;
  const shortLen = longAlongU ? roomD : roomW;
  const long = Math.min(maxEdge, longLen - inset * 2);
  const short = Math.min(maxEdge, shortLen - inset * 2);
  if (long < minEdge || short < minEdge) return null;
  return longAlongU ? { w: long, d: short, yawLocal: 0 } : { w: short, d: long, yawLocal: Math.PI / 2 };
}

function fixtureFor(rect: RectBounds, maxLength: number): { length: number } | null {
  const roomW = rect.u1 - rect.u0;
  const roomD = rect.v1 - rect.v0;
  const short = Math.min(roomW, roomD);
  if (short < 2) return null;
  return { length: Math.max(0.6, Math.min(maxLength, short - 0.9)) };
}

/** 单栋分层摆场：地面层 + 天花层 + 墙面层，逐间出。 */
export function planLayeredFurnishing(
  shell: LayeredShellInput,
  options: LayeredFurnishingOptions,
  ports: LayerFurnishingPorts,
): LayeredFurnishingPlacement[] {
  const thresholds = ports.thresholds ?? DEFAULT_LAYER_FURNISHING_THRESHOLDS;
  const maxTriangles = options.maxTriangles ?? 3000;
  const maxCoversPerRoom = options.maxCoversPerRoom ?? 1;
  const floorCovers = options.floorCovers ?? true;
  const coverId = options.layers?.floor?.cover ?? null;
  const runnerId = options.layers?.floor?.runner ?? coverId;
  const lampId = options.layers?.ceiling?.lamp ?? null;
  const wallTraceId = options.layers?.wall?.trace ?? null;

  const placements: LayeredFurnishingPlacement[] = [];
  let triangles = 0;

  const push = (
    room: LayeredRoomInput,
    roomZone: string,
    layer: FurnishingLayerKind,
    modelId: string,
    u: number,
    v: number,
    y: number,
    yawLocal: number,
    nominal: readonly [number, number],
    follow?: { readonly drift: number; readonly slack: number },
  ): boolean => {
    const piece = ports.pieceOf(modelId);
    if (triangles + piece.triangles > maxTriangles) return false;
    const world = ports.toWorld(shell.frame, { u, v });
    const yaw = yawLocal + shell.yaw;
    placements.push({
      modelId,
      roomId: shell.lotId,
      room: room.id,
      program: room.program,
      layer,
      zone: roomZone,
      x: world.x,
      z: world.z,
      y,
      yaw,
      footprint: ports.footprintAtYaw(nominal, yaw),
      height: piece.height,
      triangles: piece.triangles,
      ...(follow ? { follow } : {}),
    });
    triangles += piece.triangles;
    return true;
  };

  for (const room of shell.rooms) {
    const rect = room.rect;
    const focus = options.focus?.get(room.id);
    const baseY = room.baseY ?? shell.baseY;
    const ceilingY = room.ceilingY ?? shell.ceilingY;
    const interiorProgram = ports.normalizeProgram(room.program);
    const programRule = options.layers?.byProgram?.[interiorProgram] ?? options.layers?.byProgram?.[room.program];
    const roomCoverId = programRule?.cover ?? coverId;
    const roomRunnerId = programRule?.runner ?? programRule?.cover ?? runnerId;
    const roomLampId = programRule?.lamp ?? lampId;
    const roomCoverPiece = roomCoverId ? ports.pieceOf(roomCoverId) : null;
    const roomRunnerPiece = roomRunnerId ? ports.pieceOf(roomRunnerId) : null;
    const roomLampPiece = roomLampId ? ports.pieceOf(roomLampId) : null;
    const roomWallTraceId = programRule?.wallTrace ?? wallTraceId;
    const roomWallTracePiece = roomWallTraceId && ports.hasPart(roomWallTraceId) ? ports.pieceOf(roomWallTraceId) : null;
    const roomCoverMax = roomCoverPiece ? roomCoverPiece.size[0] : 0;
    const roomLampMax = roomLampPiece ? roomLampPiece.size[0] : 0;
    const coverPlan = floorCovers && roomCoverPiece && shell.sealed
      ? coverFor(rect, roomCoverMax, thresholds.rugInset, thresholds.rugMin)
      : null;
    const spot = focalPointOf(rect, focus, shell, coverPlan ?? undefined, thresholds.rugInset, ports);

    const cover = coverPlan;
    if (cover && roomCoverId) {
      const isRunner = (cover.w / cover.d >= 1.8 || cover.d / cover.w >= 1.8) && roomRunnerPiece;
      const id = isRunner ? roomRunnerId! : roomCoverId;
      const thickness = (isRunner ? roomRunnerPiece! : roomCoverPiece!).height;
      const slack = Math.hypot(
        Math.max(0, (rect.u1 - rect.u0 - cover.w) / 2 - thresholds.rugInset),
        Math.max(0, (rect.v1 - rect.v0 - cover.d) / 2 - thresholds.rugInset),
      );
      const coverWorld = ports.toWorld(shell.frame, spot);
      const drift = focus ? Math.hypot(coverWorld.x - focus.x, coverWorld.z - focus.z) : 0;
      for (let i = 0; i < maxCoversPerRoom; i++) {
        const ok = push(
          room,
          room.zone,
          'floor',
          id,
          spot.u,
          spot.v,
          ports.layerY('rug', baseY) - thickness,
          cover.yawLocal,
          [cover.w, cover.d],
          focus ? { drift, slack } : undefined,
        );
        if (!ok || i > 0) break;
      }
    }

    const fixture = shell.sealed && roomLampPiece ? fixtureFor(rect, roomLampMax) : null;
    const lampHeight = roomLampPiece ? roomLampPiece.height : 0;
    const headroom = ceilingY - lampHeight - ports.layerY('deck', baseY);
    if (fixture && roomLampId && headroom >= thresholds.lampClearance) {
      push(
        room,
        room.zone,
        'fixture',
        roomLampId,
        spot.u,
        spot.v,
        ceilingY - lampHeight,
        cover ? cover.yawLocal : 0,
        [fixture.length, 0.2],
      );
    }

    if (shell.sealed && roomWallTraceId && roomWallTracePiece) {
      const roomW = rect.u1 - rect.u0;
      const traceW = Math.min(roomW - 0.4, Math.max(0.2, roomWallTracePiece.size[0]));
      if (traceW >= 0.2) {
        push(
          room,
          room.zone,
          'wall',
          roomWallTraceId,
          (rect.u0 + rect.u1) / 2,
          rect.v0 + thresholds.rugInset,
          ports.layerY('deck', baseY),
          0,
          [traceW, 0.08],
        );
      }
    }
  }

  return placements;
}

/** 覆面 / 灯的落点：组质心优先，夹在房间内退让范围内；没有质心就用几何中心。 */
export function layeredFocalPoint(
  rect: RectBounds,
  input: {
    readonly shell: LayeredShellInput;
    readonly focus?: { readonly x: number; readonly z: number };
    readonly cover?: { readonly w: number; readonly d: number };
  },
  ports: LayerFurnishingPorts,
): { u: number; v: number } {
  const thresholds = ports.thresholds ?? DEFAULT_LAYER_FURNISHING_THRESHOLDS;
  return focalPointOf(rect, input.focus, input.shell, input.cover, thresholds.rugInset, ports);
}
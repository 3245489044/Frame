/**
 * 几何内核 · 立面环求解（算法 D，P1 基础通用算法）。
 *
 * 输入楼层板（来自 `solveMassingTiers`），逐层按**自身外轮廓边**成环：
 * 角块占位 → 扣除开口区间 → 按墙件实际宽度精确铺排 → 产出墙节点与权威墙标表。
 * 墙标表是线脚 / 补窗 / 挂墙装饰 / 室内家具的唯一宿主真源。
 *
 * 纯函数、零 THREE、零随机。
 */

import { edgeFrame, edgeLength, type PlacementFrame, type RoofEdge } from './frame.js';
import type { FloorPlate } from './massingTiers.js';
import { tileSpanBlocked, type Interval, type TilePolicy } from './tile.js';

export interface WallPiece {
  readonly id: string;
  readonly width: number;
  readonly height: number;
}

export interface FacadeOpening {
  readonly edgeId: string;
  /** 沿边局部坐标（与 edge.start / edge.end 同一坐标系）。 */
  readonly s0: number;
  readonly s1: number;
  readonly kind: 'door' | 'window' | 'gap';
}

export interface FacadeRingOptions {
  /** 凸角角块沿边占用宽度（米）；0 表示角部两边直接对接。 */
  readonly cornerWidth: number;
  readonly piece: WallPiece;
  readonly policy?: TilePolicy;
  readonly openings?: readonly FacadeOpening[];
  /** 墙件中心相对外轮廓边的向外偏移（米），默认 0（居中压线）。 */
  readonly outOffset?: number;
}

export interface WallNode extends PlacementFrame {
  readonly edgeId: string;
  readonly edge: RoofEdge;
  readonly level: number;
  readonly s: number;
  readonly scaleS: number;
  readonly pieceId: string;
}

export interface WallMark {
  readonly edgeId: string;
  readonly level: number;
  readonly s: number;
  readonly width: number;
  readonly axis: 'u' | 'v';
  readonly fixed: number;
  readonly outward: -1 | 1;
  readonly kind: 'wall';
  readonly pieceId: string;
}

export interface FacadeRingDiagnostic {
  readonly code: 'wall-band-missing' | 'edge-too-short' | 'coverage-gap' | 'opening-outside-edge';
  readonly message: string;
  readonly edgeId?: string;
  readonly level?: number;
}

export interface FacadeRingResult {
  readonly nodes: readonly WallNode[];
  readonly marks: readonly WallMark[];
  readonly diagnostics: readonly FacadeRingDiagnostic[];
  /** 全部层全部边的加权覆盖率（已扣角块与开口）。 */
  readonly coverage: number;
  /** 最差单边覆盖率。 */
  readonly minEdgeCoverage: number;
}

const EPS = 1e-6;

/** 墙高带宽选择（算法 14/64）：同层同带；无匹配时返回 undefined 交由调用方记缺带。 */
export function selectWallBand(pieces: readonly WallPiece[], floorHeight: number, tolerance = 0.15): WallPiece[] | undefined {
  const band = pieces.filter((p) => Math.abs(p.height - floorHeight) <= tolerance);
  return band.length > 0 ? band : undefined;
}

/**
 * 立面环求解（算法 61）：对每块楼层板的每一条外轮廓边逐条铺排。
 * 每层使用自身轮廓，退台层的转角与边长自动随该层变化。
 */
export function solveFacadeRing(plates: readonly FloorPlate[], options: FacadeRingOptions): FacadeRingResult {
  const { cornerWidth, piece } = options;
  const policy = options.policy ?? {};
  const outOffset = options.outOffset ?? 0;
  const nodes: WallNode[] = [];
  const marks: WallMark[] = [];
  const diagnostics: FacadeRingDiagnostic[] = [];
  const openings = options.openings ?? [];

  if (!(piece.width > 0) || !(piece.height > 0)) {
    diagnostics.push({ code: 'wall-band-missing', message: `墙件 ${piece.id} 尺寸非法` });
    return { nodes, marks, diagnostics, coverage: 0, minEdgeCoverage: 0 };
  }

  let totalLen = 0;
  let totalCovered = 0;
  let minEdgeCoverage = 1;

  for (const plate of plates) {
    for (const edge of plate.exteriorEdges) {
      const len = edgeLength(edge);
      if (len <= EPS) continue;
      const usableLen = len - 2 * cornerWidth;
      if (usableLen <= EPS) {
        diagnostics.push({ code: 'edge-too-short', message: `层 ${plate.level} 边 ${edge.id} 长度 ${len.toFixed(2)} 不足以容纳角块`, edgeId: edge.id, level: plate.level });
        continue;
      }
      const blocked: Interval[] = [
        { s0: edge.start, s1: edge.start + cornerWidth },
        { s0: edge.end - cornerWidth, s1: edge.end },
      ];
      for (const opening of openings) {
        if (opening.edgeId !== edge.id) continue;
        const lo = Math.min(opening.s0, opening.s1);
        const hi = Math.max(opening.s0, opening.s1);
        if (hi <= edge.start + EPS || lo >= edge.end - EPS) {
          diagnostics.push({ code: 'opening-outside-edge', message: `开口 [${lo.toFixed(2)},${hi.toFixed(2)}] 不在边 ${edge.id} 上`, edgeId: edge.id, level: plate.level });
          continue;
        }
        blocked.push({ s0: Math.max(edge.start, lo), s1: Math.min(edge.end, hi) });
      }
      const tiled = tileSpanBlocked({ s0: edge.start, s1: edge.end }, blocked, piece.width, policy);
      for (let i = 0; i < tiled.centers.length; i += 1) {
        const s = tiled.centers[i]!;
        const scaleS = tiled.scales[i]!;
        const frame = edgeFrame(edge, s, outOffset, plate.baseY);
        nodes.push({ ...frame, edgeId: edge.id, edge, level: plate.level, s, scaleS, pieceId: piece.id });
        marks.push({
          edgeId: edge.id,
          level: plate.level,
          s,
          width: piece.width * scaleS,
          axis: edge.axis,
          fixed: edge.fixed,
          outward: edge.outward,
          kind: 'wall',
          pieceId: piece.id,
        });
      }
      for (const gap of tiled.gaps) {
        diagnostics.push({
          code: 'coverage-gap',
          message: `层 ${plate.level} 边 ${edge.id} 在 [${gap.s0.toFixed(2)},${gap.s1.toFixed(2)}] 露出 ${(gap.s1 - gap.s0).toFixed(2)} m`,
          edgeId: edge.id,
          level: plate.level,
        });
      }
      // 覆盖率分母为可铺长度（总长扣角块与开口）。
      const blockedInEdge = blocked.reduce((sum, b) => sum + Math.max(0, Math.min(edge.end, b.s1) - Math.max(edge.start, b.s0)), 0);
      const effectiveLen = Math.max(EPS, len - blockedInEdge);
      const coveredLen = tiled.covered.reduce((sum, c) => sum + Math.max(0, c.s1 - c.s0), 0);
      const edgeCoverage = Math.min(1, coveredLen / effectiveLen);
      minEdgeCoverage = Math.min(minEdgeCoverage, edgeCoverage);
      totalLen += effectiveLen;
      totalCovered += Math.min(effectiveLen, coveredLen);
    }
  }

  return {
    nodes,
    marks,
    diagnostics,
    coverage: totalLen <= EPS ? 1 : totalCovered / totalLen,
    minEdgeCoverage: minEdgeCoverage === 1 && totalLen <= EPS ? 1 : minEdgeCoverage,
  };
}
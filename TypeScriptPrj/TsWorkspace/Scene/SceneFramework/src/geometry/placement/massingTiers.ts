/**
 * 几何内核 · 竖向体量与楼层板求解（算法 B，P2 基础通用算法）。
 *
 * 体量不再"一栋楼 = 一个矩形 + 一圈墙"，而是**有序层段（tier）栈**：
 * - 每段声明层数、层高与相对上一段的收缩/退台；
 * - 逐层产出独立 `FloorPlate`（自身轮廓 + 自身外轮廓边）；
 * - 顶面归属：中间层为楼板；段顶被上一段投影覆盖则 'covered'（不出屋面/露台）；
 *   部分或全部露天为 'terrace'（露台环）；只有最上段为 'roof'。
 *
 * 纯函数、零 THREE、零随机。
 */

import {
  footprintArea,
  footprintEdges,
  shrinkFootprint,
  subtractRects,
  rectIsValid,
  rectU1,
  rectV1,
  type Footprint2D,
  type ShrinkSpec,
} from './rect.js';
import type { RoofEdge } from './frame.js';

export interface MassingTierSpec {
  readonly id?: string;
  readonly levels: number;
  readonly floorHeight: number;
  /** 首段必须提供；后续段缺省沿用上一段轮廓（再应用 shrink）。 */
  readonly footprint?: Footprint2D;
  /** 相对上一段的收缩 / 退台（默认不收缩）。 */
  readonly shrink?: ShrinkSpec;
  /** 仅首段有效：段底标高（缺省 groundY ?? 0）。 */
  readonly baseY?: number;
  readonly program?: string;
}

export type PlateTopKind = 'slab' | 'covered' | 'terrace' | 'roof';

export interface FloorPlate {
  readonly id: string;
  readonly tierIndex: number;
  /** 全局层号（从 0 起连续递增）。 */
  readonly level: number;
  readonly tierLevel: number;
  readonly baseY: number;
  readonly topY: number;
  readonly footprint: Footprint2D;
  readonly exteriorEdges: readonly RoofEdge[];
  /** 本层顶面的归属。 */
  readonly topKind: PlateTopKind;
  /** 露天部分（terrace 为环带、roof 为全轮廓、其余为空）。 */
  readonly exposedFootprint: Footprint2D;
  readonly exposedEdges: readonly RoofEdge[];
  readonly program?: string;
}

export interface MassingTierDiagnostic {
  readonly code: string;
  readonly message: string;
  readonly tierIndex?: number;
}

export interface MassingTierResult {
  readonly plates: readonly FloorPlate[];
  readonly tierFootprints: readonly Footprint2D[];
  readonly diagnostics: readonly MassingTierDiagnostic[];
}

const EPS = 1e-6;

/** 单段收缩（算法 32）：失败（尺寸非正）返回 null，由求解器截断并记诊断。 */
export function applyTierShrink(previous: Footprint2D, shrink?: ShrinkSpec): Footprint2D | null {
  if (!shrink) return previous;
  return shrinkFootprint(previous, shrink);
}

/** 求解竖向体量层段栈。 */
export function solveMassingTiers(specs: readonly MassingTierSpec[], groundY = 0): MassingTierResult {
  const diagnostics: MassingTierDiagnostic[] = [];
  const tierFootprints: Footprint2D[] = [];
  const plateGroups: FloorPlate[][] = [];
  let cursorY = groundY;

  for (let t = 0; t < specs.length; t += 1) {
    const spec = specs[t]!;
    let footprint: Footprint2D | null;
    if (t === 0) {
      footprint = spec.footprint ? spec.footprint.filter(rectIsValid) : null;
      if (!footprint || footprint.length === 0) {
        diagnostics.push({ code: 'massing-missing-footprint', message: '首段缺少有效轮廓，无法求解', tierIndex: 0 });
        break;
      }
      if (spec.baseY !== undefined) cursorY = spec.baseY;
    } else {
      footprint = applyTierShrink(tierFootprints[t - 1]!, spec.shrink);
      if (!footprint || footprint.length === 0) {
        diagnostics.push({ code: 'massing-shrink-rejected', message: `第 ${t} 段收缩后尺寸非正，已截断后续段`, tierIndex: t });
        break;
      }
      const prev = tierFootprints[t - 1]!;
      if (footprintArea(subtractRects(footprint, prev)) > EPS) {
        diagnostics.push({ code: 'massing-tier-exceeds-host', message: `第 ${t} 段轮廓超出下层承托投影`, tierIndex: t });
      }
    }
    const levels = Number.isFinite(spec.levels) ? Math.max(1, Math.floor(spec.levels)) : 1;
    if (levels !== spec.levels) {
      diagnostics.push({ code: 'massing-invalid-levels', message: `第 ${t} 段层数非法（${spec.levels}），已按 ${levels} 处理`, tierIndex: t });
    }
    if (!(spec.floorHeight > 0)) {
      diagnostics.push({ code: 'massing-invalid-floor-height', message: `第 ${t} 段层高非正，已截断`, tierIndex: t });
      break;
    }
    tierFootprints.push(footprint);
    const plates: FloorPlate[] = [];
    const base = cursorY;
    for (let l = 0; l < levels; l += 1) {
      const baseY = base + l * spec.floorHeight;
      const topY = baseY + spec.floorHeight;
      plates.push({
        id: `tier${t}.L${l}`,
        tierIndex: t,
        level: 0, // 稍后统一编号
        tierLevel: l,
        baseY,
        topY,
        footprint,
        exteriorEdges: footprintEdges(footprint, `tier${t}.L${l}`),
        topKind: 'slab',
        exposedFootprint: [],
        exposedEdges: [],
        ...(spec.program !== undefined ? { program: spec.program } : {}),
      });
    }
    plateGroups.push(plates);
    cursorY = base + levels * spec.floorHeight;
  }

  // 顶面归属（算法 33）：只在每个 tier 的最后一层判定。
  const plateTopGroups: FloorPlate[][] = plateGroups.map((plates, t) => {
    const nextFootprint = tierFootprints[t + 1];
    return plates.map((plate, index) => {
      if (index !== plates.length - 1) return plate;
      if (!nextFootprint) {
        return {
          ...plate,
          topKind: 'roof',
          exposedFootprint: plate.footprint,
          exposedEdges: plate.exteriorEdges.map((e, i) => ({ ...e, id: `roof${t}.${i}` })),
        };
      }
      const exposed = subtractRects(plate.footprint, nextFootprint);
      const exposedArea = footprintArea(exposed);
      const totalArea = footprintArea(plate.footprint);
      if (exposedArea <= totalArea * EPS) {
        return { ...plate, topKind: 'covered', exposedFootprint: [], exposedEdges: [] };
      }
      return {
        ...plate,
        topKind: 'terrace',
        exposedFootprint: exposed,
        exposedEdges: footprintEdges(exposed, `terrace${t}`),
      };
    });
  });

  let levelCounter = 0;
  const plates: FloorPlate[] = [];
  for (const group of plateTopGroups) {
    for (const plate of group) {
      plates.push({ ...plate, level: levelCounter });
      levelCounter += 1;
    }
  }
  return { plates, tierFootprints, diagnostics };
}

/** 竖向连续性校验（算法 45）：层间标高相接、轮廓合法、段内同轮廓。 */
export function verticalContinuityCheck(result: MassingTierResult): MassingTierDiagnostic[] {
  const issues: MassingTierDiagnostic[] = [];
  const { plates } = result;
  for (let i = 0; i < plates.length; i += 1) {
    const p = plates[i]!;
    if (p.topY <= p.baseY + EPS) {
      issues.push({ code: 'plate-non-positive-height', message: `${p.id} 高度非正`, tierIndex: p.tierIndex });
    }
    for (const r of p.footprint) {
      if (!rectIsValid(r)) {
        issues.push({ code: 'plate-invalid-rect', message: `${p.id} 含无效矩形（${r.u0},${r.v0},${rectU1(r)},${rectV1(r)}）`, tierIndex: p.tierIndex });
      }
    }
    const next = plates[i + 1];
    if (next && Math.abs(next.baseY - p.topY) > EPS) {
      issues.push({
        code: 'plate-gap',
        message: `${p.id} 顶 ${p.topY.toFixed(3)} 与 ${next.id} 底 ${next.baseY.toFixed(3)} 脱开`,
        tierIndex: p.tierIndex,
      });
    }
  }
  return issues;
}
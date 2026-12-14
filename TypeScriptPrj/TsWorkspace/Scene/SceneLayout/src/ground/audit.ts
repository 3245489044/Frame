/**
 * 地面验收：四条通用断言 + 四项指标。
 *
 * 平地场景恒为绿；契约与规则类型见 ./types.js，纯几何助手见 ./rectUtils.js。
 */
import { bandConflictScore } from "../terrain/bands.js";
import { groundSiteOf, sampleKind } from "./rectUtils.js";
import { MIN_DECK_THICKNESS } from "./types.js";
import type { LayoutPlan } from "../plan.js";
import type {
  GroundAuditOptions,
  GroundAuditResult,
  GroundIssue,
  GroundPad,
  GroundSurface,
} from "./types.js";

export function auditGround(
  plan: LayoutPlan,
  surface: GroundSurface,
  options: GroundAuditOptions = {},
): GroundAuditResult {
  const penetrationTolerance = options.penetrationTolerance ?? 0.05;
  const shearTolerance = options.shearTolerance ?? 0.02;
  const padTolerance = options.padTolerance ?? 0.01;
  const drapeTolerance = options.drapeTolerance ?? 0.15;
  const issues: GroundIssue[] = [];
  const propsById = new Map(plan.props.map((prop) => [prop.id, prop] as const));

  let penetrationMax = 0;
  let footingMax = 0;
  let shearMax = 0;
  let deckMissing = 0;

  for (const assembly of plan.assemblies ?? []) {
    // 楼面：声明了的必须够厚；要求了楼面却没声明的直接判缺陷。
    // 两条都只查"声明的语义"，不猜几何——厚度是否真的建出来由产品自己的几何门禁管。
    if (assembly.deck) {
      if (!(assembly.deck.thickness >= MIN_DECK_THICKNESS)) {
        issues.push({
          code: "ground/deck-thickness",
          message:
            `装配体 ${assembly.id} 的楼板厚 ${assembly.deck.thickness.toFixed(3)}m，` +
            `低于 ${MIN_DECK_THICKNESS.toFixed(2)}m（再薄就是贴面，不是楼面）`,
          id: assembly.id,
        });
      }
    } else if (options.requireDeck && assembly.kind === "building") {
      deckMissing++;
      issues.push({
        code: "ground/no-deck",
        message: `装配体 ${assembly.id} 是建筑但没有声明楼面（deck）：楼内没有实体地板，只能靠地面与铺装`,
        id: assembly.id,
      });
    }

    const range = surface.range(assembly.rect);
    const penetration = range.max - assembly.baseY;
    if (penetration > penetrationMax) penetrationMax = penetration;
    if (penetration > penetrationTolerance) {
      issues.push({
        code: "ground/penetration",
        message:
          `装配体 ${assembly.id} 占地内地面最高 ${range.max.toFixed(2)}m，` +
          `基面 ${assembly.baseY.toFixed(2)}m，土高出基面 ${penetration.toFixed(2)}m`,
        id: assembly.id,
      });
    }

    // 基础埋深：只量声明了 `footing` 的装配体（产品回写实际几何深度）。
    // 没声明的旧计划不判——否则会把"还没建裙座"的历史数据当成缺陷刷满整张图。
    if (assembly.footing !== undefined) {
      const site = groundSiteOf(surface, assembly.rect);
      const required = Math.max(0, assembly.baseY - site.edge.min);
      if (required > footingMax) footingMax = required;
      if (assembly.base === "plinth" && required - assembly.footing > penetrationTolerance) {
        issues.push({
          code: "ground/footing",
          message:
            `装配体 ${assembly.id} 基面 ${assembly.baseY.toFixed(2)}m，外围最低 ${site.edge.min.toFixed(2)}m，` +
            `需要裙座 ${required.toFixed(2)}m，实际只有 ${assembly.footing.toFixed(2)}m`,
          id: assembly.id,
        });
      }
    }

    // 收口覆盖：声明了 `baseSkirt` 的建筑，基座/裙边必须把低侧与墙根盖住。
    // 只量契约语义，不猜几何——板是否真的铺出来由产品几何门禁管。
    if (assembly.baseSkirt && assembly.kind === "building") {
      const requiredSkirt = Math.max(0, assembly.baseY - range.min);
      if (requiredSkirt > assembly.baseSkirt.skirt + penetrationTolerance) {
        issues.push({
          code: "ground/base-skim",
          message:
            `装配体 ${assembly.id} 低侧落差 ${requiredSkirt.toFixed(2)}m，` +
            `裙边只有 ${assembly.baseSkirt.skirt.toFixed(2)}m，坡侧墙根未被盖住`,
          id: assembly.id,
        });
      }
    }

    const seen = new Set<string>();
    let shearMin = Infinity;
    let shearMaxLocal = -Infinity;
    for (const part of assembly.parts) {
      const prop = propsById.get(part.propId);
      if (!prop) {
        issues.push({
          code: "ground/missing-part",
          message: `装配体 ${assembly.id} 的部件 ${part.propId} 不在 props 里`,
          id: assembly.id,
        });
        continue;
      }
      if (seen.has(part.propId)) {
        issues.push({
          code: "ground/duplicate-part",
          message: `装配体 ${assembly.id} 重复登记部件 ${part.propId}`,
          id: assembly.id,
        });
        continue;
      }
      seen.add(part.propId);
      // 部件的"实际基面" = 落位 y − 自身堆叠高；同一装配体应当只有一个值。
      const base = prop.position.y - part.localY;
      if (base < shearMin) shearMin = base;
      if (base > shearMaxLocal) shearMaxLocal = base;
    }
    if (shearMin < Infinity && shearMaxLocal > -Infinity) {
      const shear = shearMaxLocal - shearMin;
      if (shear > shearMax) shearMax = shear;
      if (shear > shearTolerance) {
        issues.push({
          code: "ground/assembly-shear",
          message:
            `装配体 ${assembly.id} 的部件基面在 ${shearMin.toFixed(2)}~${shearMaxLocal.toFixed(2)}m 之间，` +
            `错台 ${shear.toFixed(2)}m（应共用同一基面）`,
          id: assembly.id,
        });
      }
    }
  }

  let padDropMax = 0;
  let padConflictShare = 0;
  for (const pad of plan.ground?.pads ?? []) {
    const stats = padStats(surface, pad);
    if (stats.drop > padDropMax) padDropMax = stats.drop;
    if (stats.mismatchShare > padConflictShare) padConflictShare = stats.mismatchShare;
    if (stats.drop > padTolerance) {
      issues.push({
        code: "ground/pad-flat",
        message: `平台 ${pad.id} 内高度落差 ${stats.drop.toFixed(2)}m，超过 ${padTolerance.toFixed(2)}m`,
        id: pad.id,
      });
    }
    // 被别的平台压掉：这不是"平台不平"，是两个平台抢同一块地（地块/房间重叠）。
    if (stats.mismatchShare > 0.02) {
      issues.push({
        code: "ground/pad-conflict",
        message:
          `平台 ${pad.id} 有 ${(stats.mismatchShare * 100).toFixed(0)}% 的面积被标高不同的平台覆盖` +
          `（${stats.foreignOwners.join(', ')}），要么让开、要么合并`,
        id: pad.id,
      });
    }
  }

  let surfaceDropMax = 0;
  for (const region of plan.zone?.surfaces ?? []) {
    const drop = surface.range(region.rect).drop;
    if (drop > surfaceDropMax) surfaceDropMax = drop;
    // 贴地是缺省（`drape !== false`）；这里只在"明确声明成平板却跨了坡"时报。
    if (region.drape === false && drop > drapeTolerance) {
      issues.push({
        code: "ground/drape",
        message:
          `表面分区 ${region.id} 跨 ${drop.toFixed(2)}m 落差却声明成平铺（drape:false），` +
          `单张平板会一侧埋进地、一侧悬空`,
        id: region.id,
      });
    }
  }

  // ─── 地形分区审计：陡坡露岩占比 / 分区冲突 / 边界落差 ───
  const terrain = terrainAudit(surface);
  if (terrain.bandConflictMax > drapeTolerance) {
    issues.push({
      code: "ground/band-conflict",
      message: `地形分区与坡度冲突度最大 ${terrain.bandConflictMax.toFixed(2)}：陡坡铺草或缓坡露岩，材质带与地形坡度脱节`,
    });
  }
  if (terrain.edgeDropMax > drapeTolerance) {
    issues.push({
      code: "ground/edge-drop",
      message: `高度场边界一圈最大落差 ${terrain.edgeDropMax.toFixed(2)}m，边界未平滑收边，存在垂直陡坎`,
    });
  }

  return {
    ok: issues.length === 0,
    issues,
    metrics: {
      pads: plan.ground?.pads.length ?? 0,
      assemblies: plan.assemblies?.length ?? 0,
      penetrationMax,
      footingMax,
      shearMax,
      padDropMax,

      padConflictShare,
      surfaceDropMax,
      deckMissing,
      slopeRockShare: terrain.slopeRockShare,
      bandConflictMax: terrain.bandConflictMax,
      edgeDropMax: terrain.edgeDropMax,
    },
  };
}

/**
 * 地形分区审计：扫高度场，统计陡坡露岩占比、分区—坡度冲突度、边界落差。
 *
 * 无高度场（纯平台/平地场景）时三项指标恒为 0，平地场景审计保持全绿、不按场景分叉。
 * 采样网格上限与 {@link rangeOf} 一致（64×64），不随占地放大无限加密。
 */
function terrainAudit(surface: GroundSurface): {
  slopeRockShare: number;
  bandConflictMax: number;
  edgeDropMax: number;
} {
  const field = surface.plan.field;
  if (!field) return { slopeRockShare: 0, bandConflictMax: 0, edgeDropMax: 0 };

  const { cell, x0, z0, nx, nz, heights } = field;
  if (nx <= 0 || nz <= 0 || heights.length < nx * nz) {
    return { slopeRockShare: 0, bandConflictMax: 0, edgeDropMax: 0 };
  }
  const sx = Math.max(1, Math.min(64, nx));
  const sz = Math.max(1, Math.min(64, nz));
  const criteria = field.bandCriteria;

  let rockCells = 0;
  let conflictMax = 0;
  let sampled = 0;
  // 边界一圈格高度：沿边界环顺序记录，用于量相邻格的局部突变（未平滑收边的陡坎），
  // 而不是边界一圈的全局极差——线性缓坡横贯全场时全局极差等于总高差，不代表边界有坎。
  const ring: Array<{ i: number; j: number; h: number }> = [];
  const H: number[][] = [];

  for (let j = 0; j < sz; j += 1) {
    H[j] = [];
    const z = z0 + cell * ((nz * j) / (sz - 1 || 1));
    for (let i = 0; i < sx; i += 1) {
      const x = x0 + cell * ((nx * i) / (sx - 1 || 1));
      const h = surface.heightAt(x, z);
      const slope = surface.slopeAt(x, z);
      const band = surface.bandAt(x, z);
      const kind = sampleKind(field, x, z);
      H[j][i] = h;
      sampled += 1;
      if (band === "rock") rockCells += 1;
      const conflict = bandConflictScore(band, slope, criteria, kind);
      if (conflict > conflictMax) conflictMax = conflict;
      if (i === 0 || i === sx - 1 || j === 0 || j === sz - 1) ring.push({ i, j, h });
    }
  }

  let edgeDrop = 0;
  if (ring.length > 0) {
    // 沿边界环取每条相邻边的局部高差；线性坡相邻格只差一格坡度，陡坎才会在相邻格出现突变。
    const inRing = (i: number, j: number) => i === 0 || i === sx - 1 || j === 0 || j === sz - 1;
    for (const p of ring) {
      const neighbors: Array<[number, number]> = [
        [p.i + 1, p.j],
        [p.i - 1, p.j],
        [p.i, p.j + 1],
        [p.i, p.j - 1],
      ];
      for (const [ni, nj] of neighbors) {
        if (ni < 0 || ni >= sx || nj < 0 || nj >= sz || !inRing(ni, nj)) continue;
        edgeDrop = Math.max(edgeDrop, Math.abs(H[p.j][p.i] - H[nj][ni]));
      }

    }
  }

  return {
    slopeRockShare: sampled > 0 ? rockCells / sampled : 0,
    bandConflictMax: conflictMax,
    edgeDropMax: edgeDrop,
  };
}

/**
 * 平台管辖范围内的高度统计。
 *
 * "平台内"只算**它自己**管辖的格：两块平台抢同一块地时，被压掉的那块不该报"不平"
 * （那不是地面问题，是重叠），所以分开算 `drop` 与 `foreignShare`。
 */
function padStats(
  surface: GroundSurface,
  pad: GroundPad,
): { drop: number; mismatchShare: number; foreignOwners: string[] } {
  const { rect } = pad;
  const step = surface.cell;
  const nx = Math.max(1, Math.min(64, Math.ceil((rect.max.x - rect.min.x) / step)));
  const nz = Math.max(1, Math.min(64, Math.ceil((rect.max.z - rect.min.z) / step)));
  let min = Infinity;
  let max = -Infinity;
  let total = 0;
  let mismatch = 0;
  const foreignOwners = new Set<string>();
  const ownHeight = surface.padHeight(pad.id);
  for (let j = 0; j <= nz; j++) {
    const z = rect.min.z + ((rect.max.z - rect.min.z) * j) / nz;
    for (let i = 0; i <= nx; i++) {
      const x = rect.min.x + ((rect.max.x - rect.min.x) * i) / nx;
      total += 1;
      const sample = surface.sample(x, z);
      if (sample.kind === "pad" && sample.owner !== pad.id) {
        // 同高的相邻平台互相压一格是常态（共墙、退让一格的走廊），不算冲突；
        // 只有标高不同却抢同一块地，才说明"谁该压平谁"没有答案。
        if (ownHeight === null || Math.abs(sample.h - ownHeight) > 0.01) {
          mismatch += 1;
          if (sample.owner) foreignOwners.add(sample.owner);
        }
        continue;
      }
      if (sample.h < min) min = sample.h;
      if (sample.h > max) max = sample.h;
    }
  }
  return {
    drop: min === Infinity ? 0 : max - min,
    mismatchShare: total > 0 ? mismatch / total : 0,
    foreignOwners: [...foreignOwners].sort(),
  };
}

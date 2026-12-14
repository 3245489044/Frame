/**
 * 立面附着层（facade detail）：把「一面墙」翻译成「贴墙件清单」。
 *
 * 定位：这是**第二层表皮**的摆放算法，不是某一种建筑的内容。
 * 输入只有立面参数（长度/高度/墙厚）、带（band）、洞口（opening）、规则表（rule）与一条随机流；
 * 输出只有「哪件规则、落在 s/y、出挑多深、要不要镜像」。它不认识任何具体 GLB 或风格。
 *
 * 五个概念（与《Docs/建筑外饰-通用框架与算法-2026-12-10.md》§3 一一对应）：
 * 1. 立面坐标系：`s` 沿墙长（以墙心为 0）、`y` 从基底向上、`n` 向外；
 * 2. 带：勒脚/墙身/腰线/檐口/女儿墙，由调用方按模块册与层高算好传进来；
 * 3. 锚点：跨中、结构线、转角、门头、窗侧、屋面内沿、女儿墙外皮；
 * 4. 掩膜：洞口矩形外扩净空，任何贴墙件与它相交就拒（这是最要紧的一条）；
 * 5. 规则表：槽位 + 允许的带/锚 + 占地 + 权重 + 上限 + 对称 + 间距。
 *
 * 一条例外：`slot:'trim'` 之间不做互斥（勒脚/腰线/檐口/壁柱是同一层皮的连续段落），
 * 它们的交接由各自的出挑深度分层，不由排布间距解决。
 *
 * 两条硬约束：
 * - **线脚确定性**：`slot:'trim'` 不消费随机，按跨/结构线逐件出，加一扇窗不会重排别的立面；
 * - **确定性抽样**：候选先排序再抽，同一 (run, rules, rng) 逐件一致。
 *
 * 货币单位是「件 / 三角」：超预算时按 屋顶 → 洞口 → 附着 → 线脚 的顺序摘，
 * 线脚最后摘（轮廓最便宜、最影响远看读法）。
 */

import { clamp } from "../util/num.js";

export type {
  FacadeAnchorKind,
  FacadeBand,
  FacadeDetailOptions,
  FacadeDetailResult,
  FacadeOpening,
  FacadePieceRule,
  FacadePlacement,
  FacadeRun,
  FacadeSide,
  FacadeSlot,
} from "./facadeDetail/types.js";

import {
  EPS,
  DEFAULT_CLEARANCE,
  type AnchorContext,
  type Candidate,
  type FacadeBand,
  type FacadeDetailOptions,
  type FacadeDetailResult,
  type FacadePieceRule,
  type FacadePlacement,
  type FacadeSide,
  type FacadeSlot,
  type Placed,
  type Rect,
} from "./facadeDetail/types.js";
import { intersects, mirrorCandidate, rectOf, tooClose, yOf } from "./facadeDetail/geometry.js";
import { candidatesFor } from "./facadeDetail/candidates.js";
import { sample } from "./facadeDetail/sample.js";

/**
 * 主入口。纯函数：不改入参，只用传进来的 `rng` 决定「挂哪件」，位置由带/锚/掩膜定。
 *
 * 出件顺序固定：线脚 → 洞口件 → 附着件 → 屋顶件。前两段不消费随机，
 * 所以加一节线脚不会让附着件整体换位（确定性只对「同样输入」成立，不对「改规则」成立）。
 */
export function planFacadeDetail(options: FacadeDetailOptions): FacadeDetailResult {
  const { run, bands, openings } = options;
  const moduleWidth = run.moduleWidth ?? 3;
  const halfL = run.length / 2;
  const clearance = options.clearance ?? DEFAULT_CLEARANCE;
  const density = options.density ?? 6;
  const maxPieces = options.maxPieces ?? 24;
  const maxTri = options.maxTri ?? 6000;
  const thicknessAt = options.thicknessAt ?? (() => run.thickness);

  const bays = Math.max(1, Math.round(run.length / moduleWidth));
  const masks: Rect[] = openings.map((opening) => ({
    s0: opening.s0 - clearance,
    s1: opening.s1 + clearance,
    y0: opening.y0 - clearance,
    y1: opening.y1 + clearance,
  }));
  const bandById = new Map(bands.map((band) => [band.id, band] as const));

  const rejected: Record<string, number> = {};
  const rejectedByModel: Record<string, Record<string, number>> = {};
  const reject = (why: string, rule?: FacadePieceRule): void => {
    rejected[why] = (rejected[why] ?? 0) + 1;
    if (rule) {
      const bucket = (rejectedByModel[rule.pieceId] ??= {});
      bucket[why] = (bucket[why] ?? 0) + 1;
    }
  };

  const placed: Placed[] = [];

  /** 件能否落在这一面：不越端、不出墙顶、不进洞口、不压已放件、不超单件上限。 */
  const accept = (candidate: Candidate, band: FacadeBand): boolean => {
    const rule = candidate.rule;
    const rect = rectOf(rule, candidate.s, candidate.y);
    if (rect.s0 < -halfL - 0.05 || rect.s1 > halfL + 0.05) {
      reject('run', rule);
      return false;
    }
    if (rect.y1 > run.height + 0.2) {
      reject('run', rule);
      return false;
    }
    if (masks.some((mask) => intersects(rect, mask))) {
      reject('opening', rule);
      return false;
    }
    // 带只约束「与带同高的小件」；壁柱/落水管这类整高件高度本来就跨带，不做上沿约束。
    const bandHeight = band.y1 - band.y0;
    if (candidate.y < band.y0 - 0.05 || (rule.height <= bandHeight + 0.01 && rect.y1 > band.y1 + 0.4)) {
      reject('band', rule);
      return false;
    }
    if (rule.maxPerRun !== undefined && placed.filter((entry) => entry.rule === rule).length >= rule.maxPerRun) {
      reject('cap', rule);
      return false;
    }
    const gap = rule.minGap ?? (rule.slot === 'trim' ? 0 : 0.15);
    // 线脚之间不互斥：勒脚、腰线、檐口、壁柱是同一层皮的连续段落，交接靠**出挑深度**分层
    // （檐口 0.30 > 勒脚/壁柱 0.16 > 腰线 0.13），而不是靠排布间距。若让它们互相排斥，
    // 逐跨出的腰线会把壁柱整根挤掉——那是排布算法的口径错误，不是几何错误。
    if (rule.slot !== 'trim') {
      for (const other of placed) {
        // 跨竖带（band）的件在 y 向已分层，交接由出挑深度承担，不做排布间距；
        // 只有同带上两件才保留 s + y 双向避让。
        if (candidate.band.id !== other.band.id) continue;
        if (tooClose(rect, rectOf(other.rule, other.s, other.y), gap, true)) {
          reject('overlap', rule);
          return false;
        }
      }
    }
    return true;
  };

  const commit = (candidate: Candidate, mirrored = false): void => {
    placed.push({
      ...candidate,
      n: thicknessAt(candidate.s) / 2 + candidate.rule.depth / 2 + EPS,
      ...(mirrored ? { mirrored: true } : {}),
    });
  };

  // ── 1. 线脚：确定性，逐跨/逐结构线/逐面一段 ──────────────────────────────
  for (const rule of options.rules) {
    if (rule.slot !== 'trim') continue;
    const bandId = rule.bands[0];
    const band = bandId ? bandById.get(bandId) : undefined;
    if (!band) continue;
    const positions: number[] = [];
    const span = rule.span ?? 'bay';
    if (span === 'bay') {
      for (let i = 0; i < bays; i++) positions.push(-halfL + (i + 0.5) * moduleWidth);
    } else if (span === 'edge') {
      for (let i = 1; i < bays; i++) positions.push(-halfL + i * moduleWidth);
    } else {
      positions.push(0);
    }
    const corners = rule.corners ?? 'none';
    if (corners === 'both' || corners === 'start') positions.push(-halfL);
    if (corners === 'both') positions.push(halfL);

    for (const s of positions) {
      const candidate: Candidate = { rule, band, s, y: yOf(rule, band), weight: 1 };
      if (!accept(candidate, band)) continue;
      commit(candidate);
    }
  }

  // ── 2. 洞口件：与洞口绑定，位置确定（不做随机），只受 maxPerRun 限制 ──────
  const placementsOf = (rule: FacadePieceRule): number => placed.filter((entry) => entry.rule === rule).length;

  for (const rule of options.rules) {
    if (rule.slot !== 'opening') continue;
    if (rule.sides && !rule.sides.includes(run.side)) continue;
    const cap = rule.maxPerRun ?? 2;
    for (const bandId of rule.bands) {
      const band = bandById.get(bandId);
      if (!band) continue;
      const ctx: AnchorContext = { bays, halfL, moduleWidth, openings, doorS: options.doorS, clearance, baysKinds: options.baysKinds };
      for (const candidate of candidatesFor(rule, band, ctx)) {
        if (placementsOf(rule) >= cap) break;
        if (!accept(candidate, band)) continue;
        commit(candidate);
      }
    }
  }

  // ── 3. 附着件：加权不放回抽样，配额 = 密度 × 立面面积 ────────────────────
  const area = run.length * run.height;
  const quota = clamp(Math.round((density * area) / 100), 0, maxPieces);
  const pool: Candidate[] = [];
  for (const rule of options.rules) {
    if (rule.slot !== 'attachment') continue;
    if (rule.sides && !rule.sides.includes(run.side)) continue;
    for (const bandId of rule.bands) {
      const band = bandById.get(bandId);
      if (!band) continue;
      const ctx: AnchorContext = { bays, halfL, moduleWidth, openings, doorS: options.doorS, clearance, baysKinds: options.baysKinds };
      for (const candidate of candidatesFor(rule, band, ctx)) {
        pool.push(candidate);
      }
    }
  }
  // 固定顺序：规则表序 → 锚类型序 → s。抽样只依赖这条顺序 + rng。
  pool.sort((a, b) => a.s - b.s);
  sample(pool, quota, options.rng, accept, commit, (candidate) => mirrorCandidate(candidate, options.doorS));

  // ── 4. 屋顶件：女儿墙内沿，一件一锚，不按密度 ────────────────────────────
  for (const rule of options.rules) {
    if (rule.slot !== 'roof') continue;
    if (rule.sides && !rule.sides.includes(run.side)) continue;
    const cap = rule.maxPerRun ?? 1;
    for (const bandId of rule.bands) {
      const band = bandById.get(bandId);
      if (!band) continue;
      const ctx: AnchorContext = { bays, halfL, moduleWidth, openings, doorS: options.doorS, clearance, baysKinds: options.baysKinds };
      for (const candidate of candidatesFor(rule, band, ctx)) {
        if (placementsOf(rule) >= cap) break;
        if (!accept(candidate, band)) continue;
        commit(candidate);
      }
    }
  }

  // ── 5. 预算：超了按 屋顶 → 洞口 → 附着 → 线脚 从后往前摘 ─────────────────
  // `maxPieces` 只管随机件（洞口/附着/屋顶）：线脚是确定性结构，件数由跨数与结构线决定，
  // 不该和抽样件抢额度——否则"3 跨的楼要挂 11 段线脚"会被 4 件的配额直接砍成半截。
  let tri = placed.reduce((sum, entry) => sum + (entry.rule.tri ?? 0), 0);
  const randomCount = (): number => placed.filter((entry) => entry.rule.slot !== 'trim').length;
  const overBudget = (): boolean => randomCount() > maxPieces || tri > maxTri;
  while (overBudget()) {
    const order: FacadeSlot[] = ['roof', 'opening', 'attachment', 'trim'];
    let victim = -1;
    for (const slot of order) {
      for (let i = placed.length - 1; i >= 0; i--) {
        if (placed[i]!.rule.slot === slot) {
          victim = i;
          break;
        }
      }
      if (victim >= 0) break;
    }
    if (victim < 0) break;
    const [removed] = placed.splice(victim, 1);
    tri -= removed?.rule.tri ?? 0;
    reject('budget', removed?.rule);
  }

  const placements: FacadePlacement[] = placed
    .slice()
    .sort((a, b) => a.y - b.y || a.s - b.s)
    .map((entry) => ({
      pieceId: entry.rule.pieceId,
      slot: entry.rule.slot,
      band: entry.band.id,
      s: entry.s,
      y: entry.y,
      n: entry.n,
      ...(entry.rule.pitch !== undefined ? { pitch: entry.rule.pitch } : {}),
      ...(entry.mirrored ? { mirrored: true } : {}),
    }));

  const slotBreakdown: Record<FacadeSlot, { count: number; tri: number }> = {
    trim: { count: 0, tri: 0 },
    opening: { count: 0, tri: 0 },
    attachment: { count: 0, tri: 0 },
    roof: { count: 0, tri: 0 },
  };
  for (const entry of placed) {
    slotBreakdown[entry.rule.slot].count += 1;
    slotBreakdown[entry.rule.slot].tri += entry.rule.tri ?? 0;
  }

  return { placements, tri, rejected, rejectedByModel, slotBreakdown };
}

/** 面朝向：件 yaw = 墙 yaw（局部 +Z 朝外）。产品侧按这张表落 u/v 与偏移。 */
export const FACADE_SIDE_YAW: Readonly<Record<FacadeSide, number>> = {
  s: Math.PI,
  n: 0,
  w: -Math.PI / 2,
  e: Math.PI / 2,
};

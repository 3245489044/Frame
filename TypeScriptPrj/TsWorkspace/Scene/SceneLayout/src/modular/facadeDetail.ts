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

import type { FacadeBayKind } from './facade.js';

export type FacadeSide = 's' | 'n' | 'w' | 'e';

/** 一面墙的立面参数。`length` 是墙心线长度，`thickness` 是墙心到外皮的 2 倍。 */
export interface FacadeRun {
  readonly side: FacadeSide;
  readonly length: number;
  readonly height: number;
  readonly thickness: number;
  /** 开间模数，默认 3。 */
  readonly moduleWidth?: number;
}

/** 一条横带：`y` 是**立面局部高度**（含基底），不是世界高度。 */
export interface FacadeBand {
  readonly id: string;
  readonly y0: number;
  readonly y1: number;
}

/** 洞口：立面局部坐标下的矩形。窗与门用同一结构，`y0 = 0` 即落地门。 */
export interface FacadeOpening {
  readonly s0: number;
  readonly s1: number;
  readonly y0: number;
  readonly y1: number;
}

export type FacadeAnchorKind =
  | 'bayCenter'
  | 'bayEdge'
  | 'runEnd'
  | 'doorHead'
  | 'windowJamb'
  | 'roofEdge'
  | 'parapetFace';

export type FacadeSlot = 'trim' | 'opening' | 'attachment' | 'roof';

export interface FacadePieceRule {
  readonly pieceId: string;
  readonly slot: FacadeSlot;
  /** 允许的带 id；非线脚可给多条（同一件在不同层高上都能挂）。 */
  readonly bands: readonly string[];
  /** 允许的锚；线脚按 `span` 出件，忽略这一项。 */
  readonly anchors: readonly FacadeAnchorKind[];
  /** 占地：沿墙宽 / 高 / 出挑深（米）。 */
  readonly width: number;
  readonly height: number;
  readonly depth: number;
  /** 抽样权重（线脚不用）。 */
  readonly weight?: number;
  /** 三角数（预算与探针用；缺省 0）。 */
  readonly tri?: number;
  /** 单面墙上限。 */
  readonly maxPerRun?: number;
  /** 主立面按门轴成对出件（镜像失败就保留单件）。 */
  readonly symmetry?: 'pair';
  /** 同带最小间距（米），缺省：线脚 0、其它 0.15。 */
  readonly minGap?: number;
  /** 线脚专用：每跨 / 每结构线（不含转角）/ 每面一段。 */
  readonly span?: 'bay' | 'edge' | 'run';
  /** 线脚专用：转角归属。相邻两面都开 'both' 会在角上叠件，调用方按面分配。 */
  readonly corners?: 'both' | 'start' | 'none';
  /** 只在这些立面出件；缺省四面都出。 */
  readonly sides?: readonly FacadeSide[];
  /** 俯仰（弧度），雨棚/挑檐用；按 `BuildingPart.pitch` 口径透传。 */
  readonly pitch?: number;
  /** 底边相对带底的内缩（米），缺省 0.05。 */
  readonly inset?: number;
  /** 贴带上沿还是带底，缺省 `bottom`。 */
  readonly alignY?: 'bottom' | 'top';
}

export interface FacadeDetailOptions {
  readonly run: FacadeRun;
  readonly bands: readonly FacadeBand[];
  readonly openings: readonly FacadeOpening[];
  readonly rules: readonly FacadePieceRule[];
  /** 附着件密度（件 / 100 m² 立面），缺省 6。 */
  readonly density?: number;
  /** 本面随机件上限（洞口/附着/屋顶，不含线脚），缺省 24。 */
  readonly maxPieces?: number;
  /** 本面三角上限，缺省 6000。 */
  readonly maxTri?: number;
  /** 洞口净空，缺省 0.2。 */
  readonly clearance?: number;
  /** 门轴 s：给了才做对称镜像。 */
  readonly doorS?: number | null;
  /** 逐跨墙厚（实墙 0.33 / 窗墙 0.30 / 门墙 0.28），缺省用 `run.thickness`。 */
  readonly thicknessAt?: (s: number) => number;
  /** 逐跨类型（solid/window/door），与 bays 同序；给了之后居中候选只落在实墙跨。 */
  readonly baysKinds?: readonly FacadeBayKind[];
  readonly rng: () => number;
}

export interface FacadePlacement {
  readonly pieceId: string;
  readonly slot: FacadeSlot;
  readonly band: string;
  /** 沿墙长（墙心为 0）。 */
  readonly s: number;
  /** 件底高度（立面局部）。 */
  readonly y: number;
  /** 出挑：从墙心线到件中心的距离（含贴面偏移），恒为正。 */
  readonly n: number;
  readonly pitch?: number;
  readonly mirrored?: boolean;
}

export interface FacadeDetailResult {
  readonly placements: readonly FacadePlacement[];
  readonly tri: number;
  /** 被拒原因计数：`opening` / `band` / `overlap` / `budget` / `run` / `exhausted`。 */
  readonly rejected: Readonly<Record<string, number>>;
  /** 按模型再细分的被拒原因（调试/探针用，运行时不消费）。 */
  readonly rejectedByModel?: Readonly<Record<string, Readonly<Record<string, number>>>>;
  /** 按 slot 拆分的件数与三角（调试/探针用）。 */
  readonly slotBreakdown?: Readonly<Record<FacadeSlot, { count: number; tri: number }>>;
}

const EPS = 0.01;
const DEFAULT_CLEARANCE = 0.2;

interface Rect {
  readonly s0: number;
  readonly s1: number;
  readonly y0: number;
  readonly y1: number;
}

interface Candidate {
  readonly rule: FacadePieceRule;
  readonly band: FacadeBand;
  readonly s: number;
  readonly y: number;
  readonly weight: number;
}

interface Placed extends Candidate {
  readonly n: number;
  readonly mirrored?: boolean;
}

const intersects = (a: Rect, b: Rect): boolean =>
  a.s0 < b.s1 && a.s1 > b.s0 && a.y0 < b.y1 && a.y1 > b.y0;

/**
 * 排布间距检测。竖带（band）不同的件分属上下层，交接由出挑深度分层、不由排布间距解决：
 * 只校验 s 向不贴边；同带两件才保留双向（s + y）避让，避免同一层皮叠件。
 */
const tooClose = (a: Rect, b: Rect, gap: number, sameBand: boolean): boolean => {
  const sOverlap = a.s0 < b.s1 + gap && a.s1 > b.s0 - gap;
  if (!sameBand) return sOverlap;
  return sOverlap && a.y0 < b.y1 + gap * 0.5 && a.y1 > b.y0 - gap * 0.5;
};

const clamp = (value: number, lo: number, hi: number): number => Math.max(lo, Math.min(hi, value));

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

  const rectOf = (rule: FacadePieceRule, s: number, y: number): Rect => ({
    s0: s - rule.width / 2,
    s1: s + rule.width / 2,
    y0: y,
    y1: y + rule.height,
  });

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

  const yOf = (rule: FacadePieceRule, band: FacadeBand): number => {
    const inset = rule.inset ?? 0.05;
    return rule.alignY === 'top' ? band.y1 - rule.height - inset : band.y0 + inset;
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
      for (const candidate of candidatesFor(rule, band, { bays, halfL, moduleWidth, openings, doorS: options.doorS, clearance, baysKinds: options.baysKinds })) {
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
      for (const candidate of candidatesFor(rule, band, { bays, halfL, moduleWidth, openings, doorS: options.doorS, clearance, baysKinds: options.baysKinds })) {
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
      for (const candidate of candidatesFor(rule, band, { bays, halfL, moduleWidth, openings, doorS: options.doorS, clearance, baysKinds: options.baysKinds })) {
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

interface AnchorContext {
  readonly bays: number;
  readonly halfL: number;
  readonly moduleWidth: number;
  readonly openings: readonly FacadeOpening[];
  readonly doorS?: number | null;
  readonly clearance: number;
  readonly baysKinds?: readonly FacadeBayKind[];
}

/** 按锚类型生成候选：位置由带/开间/洞口推，宽度只影响窗侧锚的让位量。 */
function* candidatesFor(rule: FacadePieceRule, band: FacadeBand, ctx: AnchorContext): Generator<Candidate> {
  const y = rule.alignY === 'top' ? band.y1 - rule.height - (rule.inset ?? 0.05) : band.y0 + (rule.inset ?? 0.05);

  for (const anchor of rule.anchors) {
    if (anchor === 'bayCenter' || anchor === 'roofEdge' || anchor === 'parapetFace') {
      for (let i = 0; i < ctx.bays; i++) {
        const kind = ctx.baysKinds?.[i];
        if (kind && kind !== 'solid') continue;
        yield { rule, band, s: -ctx.halfL + (i + 0.5) * ctx.moduleWidth, y, weight: rule.weight ?? 1 };
      }
      continue;
    }
    if (anchor === 'bayEdge') {
      for (let i = 1; i < ctx.bays; i++) {
        yield { rule, band, s: -ctx.halfL + i * ctx.moduleWidth, y, weight: rule.weight ?? 1 };
      }
      continue;
    }
    if (anchor === 'runEnd') {
      const endY = band.y0 + (rule.inset ?? 0.05);
      yield { rule, band, s: -ctx.halfL, y: endY, weight: rule.weight ?? 1 };
      yield { rule, band, s: ctx.halfL, y: endY, weight: rule.weight ?? 1 };
      continue;
    }
    if (anchor === 'doorHead') {
      const doorS = ctx.doorS;
      if (doorS === null || doorS === undefined) continue;
      const door = ctx.openings.find((opening) => opening.y0 <= 0.01 && doorS >= opening.s0 - 0.01 && doorS <= opening.s1 + 0.01);
      if (!door) continue;
      const head = door.y1 + ctx.clearance + 0.05;
      yield { rule, band, s: doorS, y: Math.max(head, band.y0 + (rule.inset ?? 0.05)), weight: rule.weight ?? 1 };
      continue;
    }
    if (anchor === 'windowJamb') {
      const offset = rule.width / 2 + ctx.clearance + 0.02;
      for (const opening of ctx.openings) {
        if (opening.y0 <= 0.01) continue;
        yield { rule, band, s: opening.s0 - offset, y, weight: rule.weight ?? 1 };
        yield { rule, band, s: opening.s1 + offset, y, weight: rule.weight ?? 1 };
      }
    }
  }
}

/** 加权不放回：抽中即删；被拒也删，避免在同一个坏锚上打转。 */
function sample(
  pool: Candidate[],
  quota: number,
  rng: () => number,
  accept: (candidate: Candidate, band: FacadeBand) => boolean,
  commit: (candidate: Candidate, mirrored?: boolean) => void,
  mirror: (candidate: Candidate) => Candidate | null,
): void {
  const remaining = pool.slice();
  const maxAttempts = remaining.length * 2;
  let taken = 0;
  for (let attempt = 0; attempt < maxAttempts && taken < quota && remaining.length > 0; attempt++) {
    const total = remaining.reduce((sum, entry) => sum + entry.weight, 0);
    if (total <= 0) return;
    let roll = rng() * total;
    let index = remaining.length - 1;
    for (let i = 0; i < remaining.length; i++) {
      roll -= remaining[i]!.weight;
      if (roll <= 0) {
        index = i;
        break;
      }
    }
    const [candidate] = remaining.splice(index, 1);
    if (!candidate) continue;
    if (!accept(candidate, candidate.band)) continue;
    commit(candidate);
    taken++;
    // 对称件：主立面（给了 doorS）镜像一次，镜像位不合法就保留单件。
    if (candidate.rule.symmetry === 'pair') {
      const twin = mirror(candidate);
      if (twin && accept(twin, twin.band)) commit(twin, true);
    }
  }
}

function mirrorCandidate(candidate: Candidate, doorS: number | null | undefined): Candidate | null {
  if (doorS === null || doorS === undefined) return null;
  const s = 2 * doorS - candidate.s;
  if (Math.abs(s - candidate.s) < 0.01) return null;
  return { ...candidate, s };
}

/** 面朝向：件 yaw = 墙 yaw（局部 +Z 朝外）。产品侧按这张表落 u/v 与偏移。 */
export const FACADE_SIDE_YAW: Readonly<Record<FacadeSide, number>> = {
  s: Math.PI,
  n: 0,
  w: -Math.PI / 2,
  e: Math.PI / 2,
};

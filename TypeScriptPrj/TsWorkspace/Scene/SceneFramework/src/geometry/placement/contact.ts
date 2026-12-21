/**
 * 几何内核 · 接触装配原语（Contact & Coupling Framework 内核）。
 *
 * 解决两类病根：
 * - 「对不齐」：落位只认裸坐标，没有「谁贴着谁、沿哪条面、按件实宽排」的声明；
 * - 「过齐闪烁」：两面同向共面重叠（转角通长、压缝无出口、屋面搭接无抬升）。
 *
 * 本文件只做**纯几何解算**（零 THREE / 零随机 / 零产品依赖）：
 * - 接触种类与解算规则 `resolveContact`（seat / stack / cover / butt / lap / wrap）；
 * - 角部归属 `resolveCornerRuns`（谁通长、谁缩进）；
 * - 沿面留缝铺排 `buttSlots`（只在必须满铺时给 `scaleU`，且限幅）；
 * - 按实宽环布 `ringSlotsByWidth`（替代等分站位）。
 *
 * 约定（与 frame.ts 一致）：yaw 绕 +Y，yaw=0 时局部 +u→世界 +u、局部 +v→世界 +v。
 * 面朝向：front=+v、back=−v、right=+u、left=−u；件局部 +v 指向面外法向。
 */

const EPS = 1e-9;

/** 接触种类（六种，唯一解算规则见 §4.4）。 */
export type ContactKind = 'seat' | 'stack' | 'cover' | 'butt' | 'lap' | 'wrap';

/** 角部归属：谁通长到外皮，对方缩进。 */
export type CornerOwnership = 'run-through-u' | 'run-through-v' | 'miter' | 'corner-post';

export interface CornerRule {
  readonly ownership: CornerOwnership;
  /** corner-post 时的角柱深度（米）；缺省 0。 */
  readonly postDepth?: number;
}

export interface LapRule {
  /** 沿坡面法线每道抬升（米）。用位置量表达，不进 scale。 */
  readonly liftMeters: number;
  readonly order: 'eave-to-ridge';
}

export type ContactFace = 'front' | 'back' | 'left' | 'right' | 'top' | 'bottom';

export interface ContactSpec {
  readonly kind: ContactKind;
  readonly face: ContactFace;
  /** 沿面坐标（米）：front/back 时为 u，left/right 时为 v。 */
  readonly s?: number;
  readonly y?: number;
  /** cover：外皮外凸量（米）；缺省用 `CONTACT_DEFAULTS.proudMeters`。 */
  readonly proud?: number;
  /** butt/seat：贴合缝（米）；缺省用 `CONTACT_DEFAULTS.clearanceMeters`。 */
  readonly clearance?: number;
  readonly lap?: LapRule;
  readonly corner?: CornerRule;
  /** 宿主件 id（诊断归因）。 */
  readonly hostId?: string;
}

export interface ContactPose {
  readonly u: number;
  readonly v: number;
  readonly y: number;
  readonly yaw: number;
  /** 沿局部 u 轴的单轴缩放（仅 overlap 压缝分支给出）。 */
  readonly scaleU?: number;
  readonly contact: ContactSpec;
}

/** 接触内核默认数值（产品侧由 decl-building 的 `CONTACT_SPEC` 注入覆盖）。 */
export interface ContactDefaults {
  readonly clearanceMeters: number;
  readonly proudMeters: number;
  readonly lapLiftMeters: number;
  readonly defaultCornerOwnership: CornerOwnership;
  /** butt 压缝单件最大压缩量（米），超过即退件留缝。 */
  readonly overlapTolMeters: number;
}

export const CONTACT_DEFAULTS: ContactDefaults = {
  clearanceMeters: 0.02,
  proudMeters: 0.04,
  lapLiftMeters: 0.02,
  defaultCornerOwnership: 'run-through-u',
  overlapTolMeters: 0.06,
};

/** 宿主面所在盒（局部坐标，米）。 */
export interface ContactHost {
  readonly u0: number;
  readonly u1: number;
  readonly v0: number;
  readonly v1: number;
  /** 承托顶面标高（seat/stack 用）。 */
  readonly topY?: number;
}

/** 面外法向 yaw：yaw=0 时件局部 +v 指向 +v（front）。 */
export function faceYaw(face: ContactFace): number {
  switch (face) {
    case 'front': return 0;
    case 'back': return Math.PI;
    case 'right': return Math.PI / 2;
    case 'left': return -Math.PI / 2;
    case 'top': return 0;
    case 'bottom': return Math.PI;
  }
}

/** 面外法向单位向量（u,v 平面）。 */
export function faceOutward(face: ContactFace): { readonly u: number; readonly v: number } {
  switch (face) {
    case 'front': return { u: 0, v: 1 };
    case 'back': return { u: 0, v: -1 };
    case 'right': return { u: 1, v: 0 };
    case 'left': return { u: -1, v: 0 };
    default: return { u: 0, v: 0 };
  }
}

/** 面上沿面坐标 s、向外偏移 out 的平面点。 */
export function facePoint(host: ContactHost, face: ContactFace, s: number, out = 0): { readonly u: number; readonly v: number } {
  switch (face) {
    case 'front': return { u: s, v: host.v1 + out };
    case 'back': return { u: s, v: host.v0 - out };
    case 'right': return { u: host.u1 + out, v: s };
    case 'left': return { u: host.u0 - out, v: s };
    default: return { u: s, v: (host.v0 + host.v1) / 2 };
  }
}

/** 单件最小度量（只取解算需要的实测量）。 */
export interface ContactMetric {
  /** 沿局部 u 的实宽（米）。 */
  readonly width: number;
  /** 沿局部 v 的实深（米）。 */
  readonly depth: number;
  /** 实高（米）。 */
  readonly height: number;
}

/** 单件接触解算上下文：件索引 / 道号 / 已解出的 scaleU。 */
export interface ContactContext {
  /** 沿面列表下标（lap 抬升用）。 */
  readonly index?: number;
  /** 沿面单轴缩放（butt 压缝分支）。 */
  readonly scaleU?: number;
  /** cover 等需要的基准标高；缺省 0。 */
  readonly baseY?: number;
}

/**
 * 六种接触的唯一解算：
 * - seat：落在宿主顶面（y = topY + clearance），沿面 s 定水平位；
 * - stack：上层底 = 下层**实落顶**（y = topY，不额外加 clearance）；
 * - cover：out = proud − depth/2（外凸 proud，背面嵌墙内，天然不共面）；
 * - butt / wrap：件中心落在面平面上（out = 0，由调用方给面线），沿 s 排；
 * - lap：在 butt 基础上按道号沿法向抬升 `index · liftMeters`。
 */
export function resolveContact(
  spec: ContactSpec,
  metric: ContactMetric,
  host: ContactHost,
  ctx: ContactContext = {},
  defaults: ContactDefaults = CONTACT_DEFAULTS,
): ContactPose {
  const clearance = spec.clearance ?? defaults.clearanceMeters;
  const yaw = faceYaw(spec.face);
  const s = spec.s ?? (spec.face === 'left' || spec.face === 'right'
    ? (host.v0 + host.v1) / 2
    : (host.u0 + host.u1) / 2);
  const baseY = ctx.baseY ?? spec.y ?? 0;
  const topY = host.topY ?? baseY;

  let out = 0;
  let y = baseY;
  let scaleU: number | undefined;

  switch (spec.kind) {
    case 'seat':
      y = topY + clearance;
      break;
    case 'stack':
      y = topY;
      break;
    case 'cover': {
      const proud = spec.proud ?? defaults.proudMeters;
      out = proud - metric.depth / 2;
      y = spec.y ?? ctx.baseY ?? topY;
      break;
    }
    case 'butt': {
      y = spec.y ?? ctx.baseY ?? baseY;
      scaleU = ctx.scaleU;
      break;
    }
    case 'wrap': {
      y = spec.y ?? ctx.baseY ?? baseY;
      scaleU = ctx.scaleU;
      break;
    }
    case 'lap': {
      y = spec.y ?? ctx.baseY ?? baseY;
      const lift = spec.lap?.liftMeters ?? defaults.lapLiftMeters;
      // 沿面外法向抬升，用位置量表达（不依赖 scale）。
      out = Math.max(0, ctx.index ?? 0) * lift;
      break;
    }
  }

  const p = facePoint(host, spec.face, s, out);
  return {
    u: p.u,
    v: p.v,
    y,
    yaw,
    ...(scaleU !== undefined && scaleU !== 1 ? { scaleU } : {}),
    contact: spec,
  };
}

/** 屋面法向抬升换算：沿坡面法线抬 `lift` 米 → 坡面内竖直方向需要的 y 增量（frame.y 口径）。 */
export function lapRise(liftMeters: number, pitch: number): number {
  return liftMeters / Math.max(0.2, Math.cos(pitch));
}

/** 平面盒（由四边给出），用于角部归属与环布。 */
export interface ContactBox {
  readonly u0: number;
  readonly u1: number;
  readonly v0: number;
  readonly v1: number;
}

/** 四面件实测厚度（沿各自法向的尺寸，也是转角处需要缩进给对方的量）。 */
export interface FaceDepths {
  readonly front: number;
  readonly back: number;
  readonly left: number;
  readonly right: number;
}

/** 各面有效 run 区间（沿面坐标 s）。 */
export interface CornerRuns {
  readonly front: { readonly s0: number; readonly s1: number };
  readonly back: { readonly s0: number; readonly s1: number };
  readonly left: { readonly s0: number; readonly s1: number };
  readonly right: { readonly s0: number; readonly s1: number };
}

/**
 * 角部归属 → 各面有效 run 区间：
 * - run-through-u：正/背面满 u，山面（left/right）两端缩进 `[v0 + depthFront, v1 − depthBack]`；
 * - run-through-v：山面满 v，正/背面两端缩进 `[u0 + depthLeft, u1 − depthRight]`；
 * - miter：双方各缩对方深度的一半；
 * - corner-post：双方各缩 `postDepth`。
 */
export function resolveCornerRuns(box: ContactBox, rule: CornerRule, depths: FaceDepths): CornerRuns {
  const fullU = { s0: box.u0, s1: box.u1 };
  const fullV = { s0: box.v0, s1: box.v1 };
  switch (rule.ownership) {
    case 'run-through-u':
      return {
        front: fullU,
        back: fullU,
        left: { s0: box.v0 + depths.front, s1: box.v1 - depths.back },
        right: { s0: box.v0 + depths.front, s1: box.v1 - depths.back },
      };
    case 'run-through-v':
      return {
        front: { s0: box.u0 + depths.left, s1: box.u1 - depths.right },
        back: { s0: box.u0 + depths.left, s1: box.u1 - depths.right },
        left: fullV,
        right: fullV,
      };
    case 'miter':
      return {
        front: { s0: box.u0 + depths.left / 2, s1: box.u1 - depths.right / 2 },
        back: { s0: box.u0 + depths.left / 2, s1: box.u1 - depths.right / 2 },
        left: { s0: box.v0 + depths.front / 2, s1: box.v1 - depths.back / 2 },
        right: { s0: box.v0 + depths.front / 2, s1: box.v1 - depths.back / 2 },
      };
    case 'corner-post': {
      const p = Math.max(0, rule.postDepth ?? 0);
      return {
        front: { s0: box.u0 + p, s1: box.u1 - p },
        back: { s0: box.u0 + p, s1: box.u1 - p },
        left: { s0: box.v0 + p, s1: box.v1 - p },
        right: { s0: box.v0 + p, s1: box.v1 - p },
      };
    }
  }
}

export interface ButtSlotOptions {
  /** 相邻件留缝（米），缺省 `CONTACT_DEFAULTS.clearanceMeters`。 */
  readonly clearance?: number;
  /** 单件允许压缩量（米），缺省 `CONTACT_DEFAULTS.overlapTolMeters`；为 0 时禁用 overlap。 */
  readonly overlapTol?: number;
  /**
   * 单件允许压缩量（占名义宽比例，如 0.03 = 3%）：与 `overlapTol` 取大者作为有效压缩上限。
   * 用于「模数件略大于网格单元」的铺排（台基 / 铺装）：0 或缺省 = 只用绝对上限。
   */
  readonly fitTolRatio?: number;
  /** 是否允许 overlap 分支产出 `scaleU`（出口声明支持缩放）。缺省 true。 */
  readonly allowScale?: boolean;
  readonly defaults?: ContactDefaults;
}

export interface ButtSlotResult {
  /** 相对 run 起点 s0 的件中心（绝对沿面坐标）。 */
  readonly centers: readonly number[];
  /** 各件沿面缩放（exact 时全 1；overlap 时 <1）。 */
  readonly scales: readonly number[];
  /** 相邻件之间的实际缝宽（长度 count−1）。 */
  readonly joints: readonly number[];
  readonly count: number;
  readonly mode: 'empty' | 'exact' | 'overlap' | 'gap' | 'overhang';
  /** 两端/道间最大缝宽（mode='gap' 时即溢出量）。 */
  readonly maxGap: number;
  /** 合计露出长度（>0 表示没铺满）。 */
  readonly residual: number;
}

/**
 * 沿面留缝铺排（butt 规则）：按件实宽 + clearance 排，两端齐边；
 * 放不下 round 件时：差 ≤ overlapTol 且出口允许缩放 → overlap（scaleU<1，单轴消费）；
 * 否则退件，余量均摊进相邻缝（两端齐边），mode='gap' 并上报 maxGap；
 * 单件仍放不下 → overhang。
 */
export function buttSlots(s0: number, s1: number, pieceWidth: number, options: ButtSlotOptions = {}): ButtSlotResult {
  const defaults = options.defaults ?? CONTACT_DEFAULTS;
  const clearance = Math.max(0, options.clearance ?? defaults.clearanceMeters);
  const overlapTol = Math.max(0, options.overlapTol ?? defaults.overlapTolMeters);
  const allowScale = options.allowScale !== false;
  const span = s1 - s0;
  if (span <= EPS || pieceWidth <= EPS) {
    return { centers: [], scales: [], joints: [], count: 0, mode: 'empty', maxGap: 0, residual: Math.max(0, span) };
  }
  // 数量：从 floor((span + clearance) / (piece + clearance)) 起，向上试一件看能否压缝。
  let count = Math.max(1, Math.floor((span + clearance) / (pieceWidth + clearance) + EPS));
  const fitCount = (n: number): number => n * pieceWidth + (n - 1) * clearance;
  // 尝试 n+1（需压缩 / 或刚好）。
  if (fitCount(count + 1) <= span + EPS) {
    count += 1;
    while (fitCount(count + 1) <= span + EPS) count += 1;
  } else if (count > 1 || fitCount(1) <= span) {
    const over = fitCount(count + 1) - span;
    if (allowScale && over / (count + 1) <= overlapTol + EPS) {
      // 压缝：件宽按比例收一点，缝仍为 clearance。
      const n = count + 1;
      const scale = (span - (n - 1) * clearance) / (n * pieceWidth);
      const pitch = (span - clearance) / n;
      const centers: number[] = [];
      const scales: number[] = [];
      for (let i = 0; i < n; i += 1) {
        centers.push(s0 + clearance / 2 + pitch * (i + 0.5));
        scales.push(scale);
      }
      return {
        centers,
        scales,
        joints: new Array<number>(Math.max(0, n - 1)).fill(clearance),
        count: n,
        mode: 'overlap',
        maxGap: 0,
        residual: 0,
      };
    }
  }
  const needed = fitCount(count);
  if (needed > span + EPS) {
    if (count <= 1) {
      const residual = span - pieceWidth;
      return {
        centers: [s0 + span / 2],
        scales: [1],
        joints: [],
        count: 1,
        mode: 'overhang',
        maxGap: 0,
        residual,
      };
    }
    count -= 1;
  }
  const used = fitCount(count);
  const slack = span - used;
  if (slack <= EPS) {
    const centers: number[] = [];
    let cursor = s0;
    for (let i = 0; i < count; i += 1) {
      centers.push(cursor + pieceWidth / 2);
      cursor += pieceWidth + clearance;
    }
    return {
      centers,
      scales: new Array<number>(count).fill(1),
      joints: new Array<number>(Math.max(0, count - 1)).fill(clearance),
      count,
      mode: 'exact',
      maxGap: 0,
      residual: 0,
    };
  }
  const jointGap = count > 1 ? clearance + slack / (count - 1) : 0;
  const pitch = pieceWidth + jointGap;
  const offset = count > 1 ? 0 : slack / 2;
  const centers: number[] = [];
  for (let i = 0; i < count; i += 1) centers.push(s0 + offset + pieceWidth / 2 + i * pitch);
  return {
    centers,
    scales: new Array<number>(count).fill(1),
    joints: new Array<number>(Math.max(0, count - 1)).fill(jointGap),
    count,
    mode: count > 1 ? 'gap' : 'gap',
    maxGap: Math.max(jointGap, count > 1 ? 0 : slack),
    residual: slack,
  };
}

/** 环布边名（与 resolveCornerRuns 的四个键一致）。 */
export type RingEdgeName = 'front' | 'back' | 'left' | 'right';

export interface RingPieceDim {
  readonly w: number;
  readonly d: number;
}

export interface RingSlotsOptions {
  /** 每边件数（等分 / 两端对齐站位）或 `{ across, depth }`（旧口径兼容）。 */
  readonly per?: number | { readonly across: number; readonly depth: number };
  /** 各边实际取件序列：数组按索引循环，或函数按 (edge, k) 给出（用户体宽排的出口）。 */
  readonly pieceDims: readonly RingPieceDim[] | ((edge: RingEdgeName, k: number) => RingPieceDim);
  /** 角部归属（缺省 run-through-u）。 */
  readonly corner?: CornerRule;
  /** 各面件厚（缺省 0 = 不缩进）。 */
  readonly depths?: FaceDepths;
  /** 沿外法向偏移（米）。 */
  readonly edgeOffset?: number;
  readonly clearance?: number;
  readonly overlapTol?: number;
  readonly allowScale?: boolean;
  readonly defaults?: ContactDefaults;
}

export interface RingSlotByWidth {
  readonly edge: RingEdgeName;
  /** 该边内序号。 */
  readonly index: number;
  /** 沿面坐标（格心）。 */
  readonly s: number;
  readonly u: number;
  readonly v: number;
  readonly yaw: number;
  /** 沿面缩放（exact=1；overlap<1）。 */
  readonly scale: number;
  /** 件实宽（该位实际取到的件）。 */
  readonly w: number;
  /** 本件前的缝宽（首件 0）。 */
  readonly gapBefore: number;
}

export interface RingLayout {
  readonly slots: readonly RingSlotByWidth[];
  readonly runs: CornerRuns;
  /** 每边铺排结果（含残留 / 缝读数）。 */
  readonly edges: Readonly<Record<RingEdgeName, ButtSlotResult>>;
}

const RING_EDGES: readonly RingEdgeName[] = ['front', 'right', 'back', 'left'];

function dimAt(source: RingSlotsOptions['pieceDims'], edge: RingEdgeName, k: number): RingPieceDim {
  if (typeof source === 'function') return source(edge, k);
  if (source.length === 0) return { w: 0, d: 0 };
  return source[k % source.length]!;
}

/**
 * 沿一条边/线按**逐件实宽序列**铺排（单边版 · 生成器直接调用）：
 * 依次取 `widths[k]` + clearance 推进，放不下即停；最后一件若只差 `overlapTol` 内且允许缩放 → 压缝（scale<1）；
 * 收起后余量均摊进相邻缝（两端齐边）。无 scale 的差距一律显式落成 gap（交审计报 gap-excess）。
 */
export interface RunSlot {
  /** 沿面绝对坐标（格心）。 */
  readonly center: number;
  /** 实占宽度（压缝后可能略小于名义宽）。 */
  readonly w: number;
  /** 名义宽 → 实占宽的缩放（exact=1；overlap<1）。 */
  readonly scale: number;
  /** 与前一件之间的缝（首件 0）。 */
  readonly gapBefore: number;
}

export interface RunSlotsResult {
  readonly slots: readonly RunSlot[];
  readonly count: number;
  readonly mode: ButtSlotResult['mode'];
  /** 铺排后剩余未覆盖长度（>0 表示两端/缝里留了余量）。 */
  readonly residual: number;
  readonly maxGap: number;
}

export function runSlotsByWidth(
  s0: number,
  s1: number,
  widths: readonly number[],
  options: ButtSlotOptions = {},
): RunSlotsResult {
  const defaults = options.defaults ?? CONTACT_DEFAULTS;
  const clearance = Math.max(0, options.clearance ?? defaults.clearanceMeters);
  const overlapTol = Math.max(0, options.overlapTol ?? defaults.overlapTolMeters);
  const fitRatio = Math.max(0, options.fitTolRatio ?? 0);
  const allowScale = options.allowScale !== false;
  const span = s1 - s0;
  if (span <= EPS || widths.length === 0) {
    return { slots: [], count: 0, mode: 'empty', residual: Math.max(0, span), maxGap: span };
  }
  const placed: { readonly w: number; readonly nominal: number }[] = [];
  let used = 0;
  for (const nominal of widths) {
    if (!(nominal > EPS)) break;
    const add = placed.length === 0 ? nominal : nominal + clearance;
    if (used + add <= span + EPS) {
      used += add;
      placed.push({ w: nominal, nominal });
      continue;
    }
    const over = used + add - span;
    const tol = Math.max(overlapTol, nominal * fitRatio);
    if (allowScale && over <= tol + EPS) placed.push({ w: nominal - over, nominal });
    break;
  }
  if (placed.length === 0) {
    return { slots: [], count: 0, mode: 'overhang', residual: span - widths[0]!, maxGap: 0 };
  }
  const count = placed.length;
  const sumW = placed.reduce((sum, p) => sum + p.w, 0);
  const slack = span - sumW;
  const jointGap = count > 1 ? slack / (count - 1) : 0;
  const slots: RunSlot[] = [];
  let cursor = s0;
  for (let i = 0; i < count; i += 1) {
    const p = placed[i]!;
    slots.push({
      center: cursor + p.w / 2,
      w: p.w,
      scale: p.nominal > EPS ? p.w / p.nominal : 1,
      gapBefore: i === 0 ? 0 : jointGap,
    });
    cursor += p.w + jointGap;
  }
  const shrunk = slots.some((s) => Math.abs(s.scale - 1) > 1e-9);
  const mode: ButtSlotResult['mode'] = count === 1
    ? (Math.abs(slack) <= EPS ? 'exact' : 'gap')
    : (shrunk ? 'overlap' : Math.abs(jointGap - clearance) <= 1e-6 ? 'exact' : 'gap');
  return {
    slots,
    count,
    mode,
    residual: Math.max(0, slack),
    maxGap: count === 1 ? Math.max(0, slack) : Math.max(0, jointGap),
  };
}

/** 从 `pieceDims` 端口按顺序收集宽度，直到累计超过 run 上限（含 overlapTol 压缝余量）。 */
export function collectWidthsForRun(
  span: number,
  widthAt: (k: number) => number,
  options: ButtSlotOptions = {},
): number[] {
  const defaults = options.defaults ?? CONTACT_DEFAULTS;
  const clearance = Math.max(0, options.clearance ?? defaults.clearanceMeters);
  const overlapTol = Math.max(0, options.overlapTol ?? defaults.overlapTolMeters);
  const fitRatio = Math.max(0, options.fitTolRatio ?? 0);
  const widths: number[] = [];
  let acc = 0;
  for (let k = 0; k < 4096; k += 1) {
    const w = Math.max(0, widthAt(k));
    if (w <= EPS) break;
    acc += (widths.length === 0 ? 0 : clearance) + w;
    widths.push(w);
    if (acc > span + Math.max(overlapTol, w * fitRatio) + EPS) break;
  }
  return widths;
}

/**
 * 按件实宽环布：每边在其有效 run（角部缩进后）内按**实际取到件的宽度 + clearance** 排列，
 * 两端齐边、余量均摊进相邻缝；绝对不做"等分站位 + 拿错宽件"。
 * `per` 只在没有逐件宽度（pieceDims 为空）时作等分兜底。
 */
export function ringSlotsByWidth(box: ContactBox, options: RingSlotsOptions): RingLayout {
  const defaults = options.defaults ?? CONTACT_DEFAULTS;
  const corner: CornerRule = options.corner ?? { ownership: defaults.defaultCornerOwnership };
  const depths: FaceDepths = options.depths ?? { front: 0, back: 0, left: 0, right: 0 };
  const runs = resolveCornerRuns(box, corner, depths);
  const offset = options.edgeOffset ?? 0;
  const slots: RingSlotByWidth[] = [];
  const edges = {} as Record<RingEdgeName, ButtSlotResult>;

  for (const edge of RING_EDGES) {
    const run = runs[edge];
    const yaw = faceYaw(edge);
    const widthOf = (k: number): number => Math.max(0, dimAt(options.pieceDims, edge, k).w);
    const host: ContactHost = { u0: box.u0, u1: box.u1, v0: box.v0, v1: box.v1 };
    const firstW = widthOf(0);
    let result: ButtSlotResult;
    if (firstW <= EPS) {
      // 无实宽信息 → 等分站位兜底（旧 per 口径），scale 恒 1。
      const span = run.s1 - run.s0;
      const per = options.per;
      const n = typeof per === 'number'
        ? Math.max(0, Math.floor(per))
        : per && typeof per === 'object'
          ? Math.max(0, Math.floor(edge === 'front' || edge === 'back' ? per.depth : per.across))
          : 0;
      const centers: number[] = [];
      for (let i = 0; i < n; i += 1) centers.push(run.s0 + (span / Math.max(1, n)) * (i + 0.5));
      result = {
        centers,
        scales: new Array<number>(n).fill(1),
        joints: [],
        count: n,
        mode: n > 0 ? 'exact' : 'empty',
        maxGap: 0,
        residual: 0,
      };
    } else {
      // 逐件实宽铺排：直接走单边原语 `runSlotsByWidth`（同一份逻辑，生成器调用同源）。
      const slotOptions: ButtSlotOptions = {
        ...(options.clearance !== undefined ? { clearance: options.clearance } : {}),
        ...(options.overlapTol !== undefined ? { overlapTol: options.overlapTol } : {}),
        ...(options.allowScale !== undefined ? { allowScale: options.allowScale } : {}),
        defaults,
      };
      const span = run.s1 - run.s0;
      const widths = collectWidthsForRun(span, widthOf, slotOptions);
      const laid = runSlotsByWidth(run.s0, run.s1, widths, slotOptions);
      result = {
        centers: laid.slots.map((s) => s.center),
        scales: laid.slots.map((s) => s.scale),
        joints: laid.slots.filter((_, i) => i > 0).map((s) => s.gapBefore),
        count: laid.count,
        mode: laid.mode,
        maxGap: laid.maxGap,
        residual: laid.residual,
      };
    }
    edges[edge] = result;
    for (let i = 0; i < result.count; i += 1) {
      const s = result.centers[i]!;
      const p = facePoint(host, edge, s, offset);
      slots.push({
        edge,
        index: i,
        s,
        u: p.u,
        v: p.v,
        yaw,
        scale: result.scales[i] ?? 1,
        w: widthOf(i) * (result.scales[i] ?? 1),
        gapBefore: i === 0 ? 0 : result.joints[i - 1] ?? 0,
      });
    }
  }
  return { slots, runs, edges };
}
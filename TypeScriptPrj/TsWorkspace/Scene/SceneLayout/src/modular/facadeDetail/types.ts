/**
 * 立面附着层类型契约与共享常量。
 *
 * 这一层只描述「一面墙 → 贴墙件清单」的数据结构，不做抽样、不做判定。
 * 纪律：纯类型、零 THREE、零 DOM、零随机。
 */

import type { FacadeBayKind } from "../facade.js";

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

/** 局部矩形（立面 s-y 坐标）。 */
export interface Rect {
  readonly s0: number;
  readonly s1: number;
  readonly y0: number;
  readonly y1: number;
}

/** 候选：规则 + 落点（s/y）+ 权重。 */
export interface Candidate {
  readonly rule: FacadePieceRule;
  readonly band: FacadeBand;
  readonly s: number;
  readonly y: number;
  readonly weight: number;
}

/** 已落位：候选 + 出挑 n + 镜像标记。 */
export interface Placed extends Candidate {
  readonly n: number;
  readonly mirrored?: boolean;
}

/** 候选生成所需的开间 / 洞口上下文。 */
export interface AnchorContext {
  readonly bays: number;
  readonly halfL: number;
  readonly moduleWidth: number;
  readonly openings: readonly FacadeOpening[];
  readonly doorS?: number | null;
  readonly clearance: number;
  readonly baysKinds?: readonly FacadeBayKind[];
}

/** 立面几何容差（立面专用，区别全局 1e-6）。 */
export const EPS = 0.01;
/** 洞口缺省净空（米）。 */
export const DEFAULT_CLEARANCE = 0.2;

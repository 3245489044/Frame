/**
 * 几何内核 · 件度量契约（算法 1，P0 通用算法原语）。
 *
 * 把件册的 AABB（size/height）归一为带语义的 `PieceMetric`：
 * - 坡板语义**只认件册实测坡板契约**（`slope`：构建期对 GLB 顶点拟合产出）：
 *   全坡水平进深 run / 抬升 rise / 坡角 pitch / 沿檐宽 spanU / 坡向轴 / 上坡方向 / 锚点；
 * - 不做任何"进深减半"猜测，也不再从 id 词根或 AABB 反推坡度；
 * - 未带坡板契约的低矮件归为平屋面板，高件按普通实体件处理；
 * - `storeyKit` 标记"自带壁与檐的整层件"（城堡层塔类）。
 *
 * 纯函数、零 THREE、零随机。
 */

const EPS = 1e-9;

/** 坡板锚点：局部坐标（x=u 宽、y 上、z=v 深；原点为件原点，米）。 */
export interface SlopeAnchor {
  /** 件原点在包围盒中的归一位置 [u, y, v]，如底心 [0.5, 0, 0.5]。 */
  readonly origin: readonly [number, number, number];
  /** 檐口底边中点相对原点的局部偏移 [x, y, z]。 */
  readonly eavePoint: readonly [number, number, number];
  /** 脊边（最高边）中点相对原点的局部偏移 [x, y, z]。 */
  readonly ridgePoint: readonly [number, number, number];
}

/** 坡板实测契约（与 defs `SlopeContract` 同形状；产品侧件册条目直接满足）。 */
export interface MeasureSlopeSpec {
  readonly slopeAxis: 'u' | 'v';
  readonly upDir: -1 | 1;
  readonly preSlanted: boolean;
  readonly spanU: number;
  readonly run: number;
  readonly rise: number;
  readonly pitch: number;
  readonly anchor: SlopeAnchor;
}

/** 件度量输入规格（结构化最小集；产品侧件册条目直接满足）。 */
export interface MeasureSpec {
  readonly size: readonly [number, number];
  readonly height: number;
  readonly heightClass?: 'full' | 'half';
  readonly partClass?: string;
  /** 坡板实测契约；缺省 = 非坡板件（低矮件归平屋面板）。 */
  readonly slope?: MeasureSlopeSpec;
}

/** 件册查询端口：按 id 取度量规格；缺件返回 undefined，由调用方决定报错口径。 */
export type MeasureLookup = (id: string) => MeasureSpec | undefined;

export interface PieceRoofMetric {
  /** 是否平屋面件（低矮平板）。 */
  readonly flat: boolean;
  /** 是否预倾斜坡板（件自身带坡面几何，落位时只做残差俯仰补偿）。 */
  readonly preSlanted: boolean;
  /** 坡向轴：件局部沿哪个轴起坡（'u' = x 轴，'v' = z 轴）。 */
  readonly slopeAxis: 'u' | 'v';
  /** 上坡方向（檐→脊）沿坡轴的正负：-1 = 高边在局部负端（upDir='-v'）。 */
  readonly upDir: -1 | 1;
  /** 全坡水平投影进深（檐→脊，米）。 */
  readonly run: number;
  /** 全坡竖直抬升（米）。 */
  readonly rise: number;
  /** 坡角（弧度）。 */
  readonly pitch: number;
  /** 沿檐宽（米）。 */
  readonly spanU: number;
  /** 落位锚点：件原点 / 檐口底边中点 / 脊边中点。 */
  readonly anchor: SlopeAnchor;
}

export interface PieceMetric {
  readonly id: string;
  /** 实际占位宽深（沿局部 u、v）。 */
  readonly span: { readonly u: number; readonly v: number };
  readonly height: number;
  /** 构件原点在包围盒中的归一位置：默认平面居中、底面对齐。 */
  readonly origin: { readonly x: number; readonly y: number; readonly z: number };
  /** 竖向占位与拼接方式。 */
  readonly vertical: { readonly base: number; readonly top: number; readonly joint: 'butt' | 'overlap' };
  readonly roof?: PieceRoofMetric;
  /** 自带壁与檐的整层件（城堡层塔 / 层件）。 */
  readonly storeyKit: boolean;
  readonly partClass?: string;
  readonly heightClass: 'full' | 'half';
}

export interface MeasureOptions {
  /** 低于等于该高度且无坡板契约的件视为平屋面板（米），默认 0.5。 */
  readonly flatHeight?: number;
  /** 半高件词根（与 catalog 口径一致的缺省集；可被件册 heightClass 覆盖）。 */
  readonly storeyKitClass?: string;
}

function inferHeightClass(spec: MeasureSpec): 'full' | 'half' {
  if (spec.heightClass) return spec.heightClass;
  return 'full';
}

function cloneTuple(t: readonly [number, number, number]): [number, number, number] {
  return [Number(t[0]) || 0, Number(t[1]) || 0, Number(t[2]) || 0];
}

function slopeRoofOf(spec: MeasureSlopeSpec): PieceRoofMetric | undefined {
  const run = Number(spec.run);
  const rise = Number(spec.rise);
  const pitch = Number(spec.pitch);
  const spanU = Number(spec.spanU);
  if (!(run > EPS) || !(rise > EPS) || !(pitch > EPS) || !(spanU > EPS)) return undefined;
  if (spec.slopeAxis !== 'u' && spec.slopeAxis !== 'v') return undefined;
  if (spec.upDir !== 1 && spec.upDir !== -1) return undefined;
  return {
    flat: false,
    preSlanted: spec.preSlanted !== false,
    slopeAxis: spec.slopeAxis,
    upDir: spec.upDir,
    run,
    rise,
    pitch,
    spanU,
    anchor: {
      origin: cloneTuple(spec.anchor.origin),
      eavePoint: cloneTuple(spec.anchor.eavePoint),
      ridgePoint: cloneTuple(spec.anchor.ridgePoint),
    },
  };
}

/** 从件册条目构建度量（可单测，不依赖真实模型库）。 */
export function measurePartSpec(id: string, spec: MeasureSpec, options: MeasureOptions = {}): PieceMetric {
  const flatHeight = options.flatHeight ?? 0.5;
  const width = Math.max(0, spec.size[0]);
  const depth = Math.max(0, spec.size[1]);
  const height = Math.max(0, spec.height);

  let roof: PieceRoofMetric | undefined;
  if (spec.slope) {
    roof = slopeRoofOf(spec.slope);
  }
  if (!roof && height <= flatHeight) {
    roof = {
      flat: true,
      preSlanted: false,
      slopeAxis: 'v',
      upDir: -1,
      run: depth,
      rise: 0,
      pitch: 0,
      spanU: width,
      anchor: {
        origin: [0.5, 0, 0.5],
        eavePoint: [0, 0, depth / 2],
        ridgePoint: [0, 0, -depth / 2],
      },
    };
  }
  const anchorOrigin = roof?.slopeAxis !== undefined && !roof.flat ? roof.anchor.origin : undefined;

  return {
    id,
    span: { u: width, v: depth },
    height,
    origin: anchorOrigin
      ? { x: anchorOrigin[0], y: anchorOrigin[1], z: anchorOrigin[2] }
      : { x: 0.5, y: 0, z: 0.5 },
    vertical: { base: 0, top: height, joint: 'butt' },
    ...(roof ? { roof } : {}),
    storeyKit: options.storeyKitClass !== undefined && spec.partClass === options.storeyKitClass,
    ...(spec.partClass !== undefined ? { partClass: spec.partClass } : {}),
    heightClass: inferHeightClass(spec),
  };
}

/** 经注入的件册端口读取并归一；缺件返回 undefined。 */
export function measurePiece(
  id: string,
  lookup: MeasureLookup,
  options: MeasureOptions = {},
): PieceMetric | undefined {
  const spec = lookup(id);
  return spec ? measurePartSpec(id, spec, options) : undefined;
}
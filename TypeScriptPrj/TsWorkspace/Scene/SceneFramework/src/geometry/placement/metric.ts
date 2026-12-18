/**
 * 几何内核 · 件度量契约（算法 1，P0 通用算法原语）。
 *
 * 把件册的 AABB（size/height）归一为带语义的 `PieceMetric`：
 * - 坡度语义**只认件册显式标注**（`pitch` / `roofRun`），不从 AABB 反推；
 * - 未标注坡度的低矮平件归为平屋面板，高件按普通实体件处理；
 * - `storeyKit` 标记"自带壁与檐的整层件"（城堡层塔类）。
 *
 * 纯函数、零 THREE、零随机。
 */

/** 件度量输入规格（结构化最小集；产品侧件册条目直接满足）。 */
export interface MeasureSpec {
  readonly size: readonly [number, number];
  readonly height: number;
  readonly heightClass?: 'full' | 'half';
  readonly partClass?: string;
  readonly pitch?: number;
  readonly roofRun?: number;
}

/** 件册查询端口：按 id 取度量规格；缺件返回 undefined，由调用方决定报错口径。 */
export type MeasureLookup = (id: string) => MeasureSpec | undefined;

export interface PieceRoofMetric {
  /** 是否平屋面件（低矮平板）。 */
  readonly flat: boolean;
  /** 是否预倾斜坡板（件自身带坡面几何，落位时需 pitch 补偿）。 */
  readonly preSlanted: boolean;
  /** 坡向轴：面板局部沿哪个轴起坡（缺省 'v'，与既有屋面件口径一致）。 */
  readonly planeAxis: 'u' | 'v';
  /** 檐口侧（局部轴负/正端），默认 'low' 对应 -1。 */
  readonly eaveSide: -1 | 1;
  /** 半坡水平投影进深（米）。 */
  readonly run: number;
  /** 半坡竖直抬升（米）。 */
  readonly rise: number;
  /** 坡角（弧度）。 */
  readonly pitch: number;
  /** 坡角是否为推算值（件册只给了 roofRun、没给显式 pitch）；供选择器排除语义可疑的件。 */
  readonly pitchInferred: boolean;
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
  /** 低于等于该高度且无坡度标注的屋面件视为平屋面板（米），默认 0.5。 */
  readonly flatHeight?: number;
  /** 半高件词根（与 catalog 口径一致的缺省集；可被件册 heightClass 覆盖）。 */
  readonly storeyKitClass?: string;
}

function inferHeightClass(spec: MeasureSpec): 'full' | 'half' {
  if (spec.heightClass) return spec.heightClass;
  return 'full';
}

/** 从件册条目构建度量（可单测，不依赖真实模型库）。 */
export function measurePartSpec(id: string, spec: MeasureSpec, options: MeasureOptions = {}): PieceMetric {
  const flatHeight = options.flatHeight ?? 0.5;
  const width = Math.max(0, spec.size[0]);
  const depth = Math.max(0, spec.size[1]);
  const height = Math.max(0, spec.height);

  let roof: PieceRoofMetric | undefined;
  const isRoofLike = spec.partClass === 'roof' || spec.pitch !== undefined || spec.roofRun !== undefined || height <= flatHeight;
  if (isRoofLike) {
    if (height <= flatHeight && spec.pitch === undefined && spec.roofRun === undefined) {
      roof = {
        flat: true,
        preSlanted: false,
        planeAxis: 'v',
        eaveSide: -1,
        run: depth / 2,
        rise: 0,
        pitch: 0,
        pitchInferred: false,
      };
    } else {
      const run = spec.roofRun ?? depth / 2;
      const pitch = spec.pitch ?? Math.atan2(height, Math.max(0.01, run));
      const rise = spec.pitch !== undefined ? Math.tan(spec.pitch) * run : height;
      roof = {
        flat: false,
        preSlanted: true,
        planeAxis: 'v',
        eaveSide: -1,
        run,
        rise,
        pitch,
        pitchInferred: spec.pitch === undefined,
      };
    }
  }

  return {
    id,
    span: { u: width, v: depth },
    height,
    origin: { x: 0.5, y: 0, z: 0.5 },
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
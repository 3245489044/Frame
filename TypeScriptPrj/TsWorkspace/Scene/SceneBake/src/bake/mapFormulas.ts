/**
 * 参数域映射的**公式实现**：`table`。
 *
 * 为什么要有它
 * ------------
 * `net`（控制点网）是「人把每一行每一列的点给出来」，读得懂，但它是**采样结果**：
 * 一张脸 133×30 就是 3990 个点、11970 个数字，而且它只是某条公式在某个密度下的快照——
 * 换密度要重给、改一处要在生成器里重算、框架侧拿不到算法。
 *
 * `table` 把同一张脸写成公式：
 *
 *   截面基底   section.profile  沿 y 的站表 [y, cz, rx, rz] + 超椭圆指数 + 环向谐波
 *   三条调制   mid / spread / width  沿 y 的一维曲线（正中前凸、横向半宽、横向宽度系数）
 *   特征带     features            一条 y 剖面 × 一个以 φ 为中心的 cos² 窗（眼窝、颧丘）
 *   列角       v*360 连续取值       （不再需要 30 个控制列：那 30 列只是 net 的插值骨架）
 *
 * 合成规则（与产品侧的 faceNet 逐字一致）：
 *
 *   [bx, bz] = section(y, φ)              // bx=rx·u·widthScale, bz=rz·v·depthScale
 *   front    = max(0, sin φ)              // 只作用正面：背面不加肉
 *   z        = bz + mid(y)·lateral(φ,σ(y))·front + Σ 特征(y)·窗(φ,φᵢ,hᵢ)·front
 *   x        = bx · width(y)
 *
 * 两条硬规则（继承自产品侧的实测结论，别在这里「优化」掉）：
 * 1) 任何特征都必须是**沿 y 的连续曲线**；写成「某段 y 里加一点」会在边界留下硬棱。
 * 2) cos² 窗在 ±half 处值与一阶导同时归零，否则窗边出现曲率峰（硬光下一圈亮环）。
 */

import type { ParamMap, ParamPoint } from "./paramGrid.js";
import { evalKnotSeries, type KnotSeries } from "./coefficient.js";
import { sampleMonotone } from "./profileFormula.js";
import { sampleProfileSpline } from "./shapeKernel.js";

/** 一维曲线（点对）：`[[自变量, 值], ...]`。 */
export type CurveTable = readonly (readonly [number, number])[];

/** 截面谐波：`cos(k·(φ−phase))` 同时调制左右宽度与前后厚度。 */
export interface SectionHarmonic {
  readonly k: number;
  /** 相位（度）。0 → 波峰正对 ±x；90 → 正对 +z（鼻脊）。 */
  readonly phase?: number;
  readonly ampX?: KnotSeries;
  readonly ampZ?: KnotSeries;
}

/**
 * 截面公式：基底站表 + 超椭圆指数 + 环向谐波。
 *
 * 站表是 `[y, cz, rx, rz]`：`cz` 是轴线在该高度的前后位置，`rx/rz` 是横/深半轴。
 * 插值走 C2 自然样条（数学在 C# `Plate.Shape` 里，经 WASM 调用），因为头壳、眼周补片
 * 都在同一条样条上取点——用单调三次会在站间差出零点几毫米，补片边缘就会露出一圈台阶。
 */
export interface SectionSpec {
  readonly profile: readonly (readonly number[])[];
  /** 站表采样数（默认 256）：越大越接近解析样条，代价只是一次性内存。 */
  readonly profileSamples?: number;
  /** 超椭圆指数曲线（t∈[0,1]）；缺省 2 = 椭圆。 */
  readonly power?: KnotSeries;
  readonly harmonics?: readonly SectionHarmonic[];
}

export interface TableMapSpec {
  readonly section: SectionSpec;
  /** 正中矢状面前凸量（米）。 */
  readonly mid: CurveTable;
  /** 该高度的横向半宽（度）。 */
  readonly spread: CurveTable;
  /** 横向宽度系数（乘在基底 x 上）。 */
  readonly width?: CurveTable;
  /** 特征带：每条 = 一条 y 剖面 × 一个 cos² 窗。 */
  readonly features?: readonly {
    readonly phi: number;
    readonly half: number;
    readonly profile: CurveTable;
  }[];
}

const DEFAULT_PROFILE_SAMPLES = 256;
const CURVE_SAMPLES = 512;

/** 均匀采样的表 → 线性查表（表外夹紧）。用于 mid/spread/width 与场函数。 */
function makeCurveSampler(table: CurveTable): (x: number) => number {
  const sorted = [...table].sort((a, b) => a[0]! - b[0]!);
  if (sorted.length === 0) return () => 0;
  if (sorted.length === 1) return () => sorted[0]![1]!;
  const ts = sorted.map((row) => row[0]!);
  const vs = sorted.map((row) => row[1]!);
  // 单调三次：产品侧 mid/spread/width 用的就是 PCHIP（保形、不过冲），这里复用同一份实现。
  const dense = sampleMonotone(ts, vs, CURVE_SAMPLES);
  const t0 = ts[0]!;
  const t1 = ts[ts.length - 1]!;
  const span = t1 - t0 || 1;
  return (x: number): number => {
    if (x <= t0) return dense[0]!;
    if (x >= t1) return dense[dense.length - 1]!;
    const at = ((x - t0) / span) * (CURVE_SAMPLES - 1);
    const i = Math.min(CURVE_SAMPLES - 2, Math.floor(at));
    const f = at - i;
    return dense[i]! * (1 - f) + dense[i + 1]! * f;
  };
}

/** 以 phi 为中心、半宽 half 的 cos² 窗；±half 处值与一阶导同时归零。 */
function bumpAt(deg: number, phiCenter: number, phiHalf: number): number {
  let d = Math.abs(deg - phiCenter);
  if (d > 180) d = 360 - d;
  if (d >= phiHalf) return 0;
  const c = Math.cos((Math.PI / 2) * (d / phiHalf));
  return c * c;
}

/** 以正面（90°）为中心的 cos² 衰减，半宽 sigma 随高度变化（度）。 */
function lateral(deg: number, sigma: number): number {
  const a = deg > 180 ? 360 - deg : deg;
  const dphi = Math.abs(a - 90);
  if (dphi >= sigma) return 0;
  const c = Math.cos((Math.PI / 2) * (dphi / sigma));
  return c * c;
}

interface SectionSampler {
  readonly y0: number;
  readonly y1: number;
  /** `(y, φ度) → [x, z, cz]`（节点局部坐标，米）。 */
  readonly at: (y: number, deg: number) => ParamPoint;
}

/** 把截面公式编译成采样器（站表走 C2 样条，指数与谐波走结曲线）。 */
export function createSectionSampler(section: SectionSpec): SectionSampler {
  const rows = section.profile.map((row) => {
    if (row.length < 4) {
      throw new Error("paramGrid: section.profile 每行必须是 [y, cz, rx, rz]");
    }
    const nums = row.slice(0, 4).map((item) => Number(item));
    if (!nums.every((item) => Number.isFinite(item))) {
      throw new Error("paramGrid: section.profile 分量必须是有限数");
    }
    return nums as number[];
  });
  if (rows.length < 2) throw new Error("paramGrid: section.profile 至少 2 站");

  const ts = rows.map((row) => row[0]!);
  const samples = Math.max(
    rows.length,
    Math.min(DEFAULT_PROFILE_SAMPLES * 4, Math.round(section.profileSamples ?? DEFAULT_PROFILE_SAMPLES)),
  );
  const c = sampleProfileSpline(ts, rows.map((row) => row[1]!), samples, -1e9);
  const rx = sampleProfileSpline(ts, rows.map((row) => row[2]!), samples, -1e9);
  const rz = sampleProfileSpline(ts, rows.map((row) => row[3]!), samples, -1e9);

  const y0 = ts[0]!;
  const y1 = ts[ts.length - 1]!;
  const span = y1 - y0 || 1;
  const denseAt = (values: readonly number[], y: number): number => {
    const at = ((y - y0) / span) * (samples - 1);
    if (at <= 0) return values[0]!;
    if (at >= samples - 1) return values[samples - 1]!;
    const i = Math.floor(at);
    const f = at - i;
    return values[i]! * (1 - f) + values[i + 1]! * f;
  };

  const power = section.power && section.power.length > 0 ? section.power : undefined;
  const harmonics = (section.harmonics ?? []).map((item) => ({
    k: item.k,
    phase: ((item.phase ?? 0) * Math.PI) / 180,
    ampX: item.ampX ?? [],
    ampZ: item.ampZ ?? [],
  }));

  return {
    y0,
    y1,
    at: (y: number, deg: number): ParamPoint => {
      const cz = denseAt(c, y);
      const ex = denseAt(rx, y);
      const ez = denseAt(rz, y);
      const t = (y - y0) / span;
      const p = power ? evalKnotSeries(power, t) : 2;
      const phi = (deg * Math.PI) / 180;
      const cos = Math.cos(phi);
      const sin = Math.sin(phi);
      const u = p !== 2 ? Math.sign(cos) * Math.abs(cos) ** (2 / p) : cos;
      const v = p !== 2 ? Math.sign(sin) * Math.abs(sin) ** (2 / p) : sin;
      let widthScale = 1;
      let depthScale = 1;
      for (const harm of harmonics) {
        const wave = Math.cos(harm.k * (phi - harm.phase));
        widthScale += evalKnotSeries(harm.ampX, t) * wave;
        depthScale += evalKnotSeries(harm.ampZ, t) * wave;
      }
      return [ex * u * widthScale, ez * v * depthScale, cz];
    },
  };
}

/** 公式映射：`(u,v) → 点 + 法线`。u 是归一化高度，v 是绕 y 的角度（0=+x，0.25=+z）。 */
export function createTableMap(spec: TableMapSpec): ParamMap {
  const section = createSectionSampler(spec.section);
  const mid = makeCurveSampler(spec.mid);
  const spread = makeCurveSampler(spec.spread);
  const width = spec.width ? makeCurveSampler(spec.width) : () => 1;
  const features = (spec.features ?? []).map((item) => ({
    phi: item.phi,
    half: item.half,
    curve: makeCurveSampler(item.profile),
  }));

  const yAt = (u: number): number => section.y0 + (section.y1 - section.y0) * u;

  const pointAt = (u: number, v: number): ParamPoint => {
    const y = yAt(u);
    if (u <= 0 || u >= 1) {
      // 极点：整圈收成一点，否则顶部/底部会留一个开口（与 net 行收拢同一处理）。
      const [, , cz] = section.at(y, 0);
      return [0, y, cz];
    }
    const deg = v * 360;
    const [bx, bz, cz] = section.at(y, deg);
    const front = Math.max(0, Math.sin((deg * Math.PI) / 180));
    const sigma = Math.max(6, spread(y));
    let z = cz + bz + mid(y) * lateral(deg, sigma) * front;
    for (const feature of features) {
      z += feature.curve(y) * bumpAt(deg, feature.phi, feature.half) * front;
    }
    return [bx * width(y), y, z];
  };

  const h = 1e-3;
  const cross = (a: ParamPoint, b: ParamPoint): ParamPoint => [
    a[1]! * b[2]! - a[2]! * b[1]!,
    a[2]! * b[0]! - a[0]! * b[2]!,
    a[0]! * b[1]! - a[1]! * b[0]!,
  ];
  const sub = (a: ParamPoint, b: ParamPoint): ParamPoint => [a[0]! - b[0]!, a[1]! - b[1]!, a[2]! - b[2]!];
  const wrapV = (v: number): number => ((v % 1) + 1) % 1;

  const probe = cross(sub(pointAt(0.5, 0.25 + h), pointAt(0.5, 0.25 - h)), sub(pointAt(0.5 + h, 0.25), pointAt(0.5 - h, 0.25)));
  const sign = probe[2]! < 0 ? -1 : 1;

  return (u: number, v: number) => {
    const point = pointAt(u, v);
    const du = sub(pointAt(Math.min(1, u + h), v), pointAt(Math.max(0, u - h), v));
    const dv = sub(pointAt(u, wrapV(v + h)), pointAt(u, wrapV(v - h)));
    const n = cross(du, dv);
    const length = Math.hypot(n[0]!, n[1]!, n[2]!);
    if (length < 1e-12) {
      // 极点处 v 向退化，法线取轴向（几何法线最终由 computeVertexNormals 重算）。
      return { point, normal: [0, u <= 0 ? -1 : 1, 0] };
    }
    return {
      point,
      normal: [(n[0]! / length) * sign, (n[1]! / length) * sign, (n[2]! / length) * sign],
    };
  };
}
/**
 * 参数读取共享基础（E 层）。
 *
 * 只做「读取 + 校验 + 归一化」，不产几何、不实现插值/选站/采样算法。
 * 环向段数表是每个 kind 的参数名、缺省值与合法区间的唯一来源：门禁要靠它算
 * 「每特征周期几个顶点」，几何侧要靠它读段数；两边各写一份迟早分叉。
 */

import { SceneBakeError } from "../../../errors.js";
/** 可选弦高容限 `refineSagitta`：不写返回 undefined（走历史 refine 倍数）；写了必须在 (0, 0.05] 米。 */
export function readOptionalSagitta(params: Readonly<Record<string, unknown>>, key = "refineSagitta"): number | undefined {
  const value = params[key];
  if (value === undefined || value === null) return undefined;
  if (typeof value !== "number" || !Number.isFinite(value) || value <= 0 || value > 0.05) {
    throw new SceneBakeError("props/param-invalid", `参数 ${key} 必须在 (0, 0.05] 米内，实际: ${String(value)}`, { value });
  }
  return value;
}

import { readFiniteNumber } from "../validate.js";
import { MAX_SWEEP_SIDES } from "../../shape/sweep.js";
import { readPleats } from "./surface.js";

/** 环向段数档位表：参数名 / 缺省 / 合法区间。 */
const RING_SEGMENTS: Record<string, { key: "segments" | "sides"; fallback: number; min: number; max: number }> = {
  lathe: { key: "segments", fallback: 28, min: 3, max: 128 },
  panel: { key: "sides", fallback: 32, min: 3, max: 128 },
  sweep: { key: "sides", fallback: 16, min: 3, max: MAX_SWEEP_SIDES },
};

export function ringSegments(
  kind: "lathe" | "panel" | "sweep",
  params: Readonly<Record<string, unknown>>,
): number;
export function ringSegments(kind: string, params: Readonly<Record<string, unknown>>): number | undefined;
export function ringSegments(kind: string, params: Readonly<Record<string, unknown>>): number | undefined {
  const spec = RING_SEGMENTS[kind];
  if (spec === undefined) return undefined;
  return Math.round(readFiniteNumber(params, spec.key, spec.fallback, spec.min, spec.max));
}

/** 数字参数：缺省回落，越界/非有限直接拒绝（实现见 `params/validate.js`）。 */
export const readNumber = readFiniteNumber;

/** 尺寸：正标量或三元正数组。 */
export function readSize(
  params: Readonly<Record<string, unknown>>,
  key: string,
  fallback: [number, number, number],
): [number, number, number] {
  const value = params[key];
  if (value === undefined) return fallback;
  if (typeof value === "number" && Number.isFinite(value) && value > 0) return [value, value, value];
  if (Array.isArray(value) && value.length === 3) {
    const tuple = value.map((item) => Number(item));
    if (tuple.every((item) => Number.isFinite(item) && item > 0)) return [tuple[0], tuple[1], tuple[2]];
  }
  throw new SceneBakeError("props/param-invalid", `参数 ${key} 必须是正数或三元正数组`, { key, value });
}

/** 材质 id：缺省 m_default，空串/非字符串拒绝。 */
export function readMaterialId(params: Readonly<Record<string, unknown>>): string {
  const value = params["material"];
  if (value === undefined) return "m_default";
  if (typeof value !== "string" || value.length === 0) {
    throw new SceneBakeError("props/param-invalid", "参数 material 必须是非空字符串", { value });
  }
  return value;
}

/** 圆角：默认 2 cm（机加工道具的常见棱边），薄板按最薄边 45% 自动收敛；显式超限直接拒绝。 */
export function readBevel(params: Readonly<Record<string, unknown>>, size: readonly [number, number, number]): number {
  const limit = Math.min(size[0], size[1], size[2]) * 0.45;
  const value = params["bevel"];
  if (value === undefined) return Math.min(0.02, limit);
  if (typeof value !== "number" || !Number.isFinite(value) || value < 0) {
    throw new SceneBakeError("props/param-invalid", `参数 bevel 必须是非负数字，实际: ${String(value)}`, { value });
  }
  if (value > limit) {
    throw new SceneBakeError(
      "props/param-invalid",
      `参数 bevel=${value} 超过最薄边允许的 ${limit.toFixed(4)}（圆角不能吃掉形体）`,
      { bevel: value, limit },
    );
  }
  return value;
}

/** 主面外凸：默认关闭（低密度网格上外凸会放大「每三角一档」的色阶），显式 0 关闭。 */
export function readBulge(params: Readonly<Record<string, unknown>>, size: readonly [number, number, number]): number {
  const value = params["bulge"];
  if (value === undefined) return 0; // 默认关闭：低密度网格上外凸会放大「每三角一档」的色阶
  if (typeof value !== "number" || !Number.isFinite(value) || value < 0) {
    throw new SceneBakeError("props/param-invalid", `参数 bulge 必须是非负数字，实际: ${String(value)}`, { value });
  }
  return value;
}

/** 圆角弧度细分：默认 2（三角数 = 12 + 16s + 16s²，s=2 为 108）。 */
export function readSegments(params: Readonly<Record<string, unknown>>): number {
  const value = params["bevelSegments"];
  if (value === undefined) return 2;
  if (typeof value !== "number" || !Number.isFinite(value)) {
    throw new SceneBakeError("props/param-invalid", `参数 bevelSegments 必须是数字，实际: ${String(value)}`, { value });
  }
  const rounded = Math.round(value);
  if (rounded < 1 || rounded > 8) {
    throw new SceneBakeError("props/param-invalid", `参数 bevelSegments=${value} 超出 1–8`, { value });
  }
  return rounded;
}

/** 环向采样画像：给门禁判断「每特征周期几个顶点」，不产几何。 */
export interface RingSampling {
  readonly segments: number;
  /** 该 kind 允许的最大段数：建议值不能越过它。 */
  readonly maxSegments: number;
  /** 特征周期数（目前只有 `pleats.count`）：0 = 这件的环向没有周期特征。 */
  readonly periodCount: number;
}

/** 读一件的环向采样画像；不是环向原语（盒、椭球……）返回 `undefined`。 */
export function readRingSampling(
  kind: string,
  params: Readonly<Record<string, unknown>>,
): RingSampling | undefined {
  const spec = RING_SEGMENTS[kind];
  if (spec === undefined) return undefined;
  const pleats = readPleats(params);
  return {
    segments: Math.round(readFiniteNumber(params, spec.key, spec.fallback, spec.min, spec.max)),
    maxSegments: spec.max,
    periodCount: pleats && pleats.depth > 0 ? Math.round(pleats.count) : 0,
  };
}

/** 任意一点（允许 0 与负值，因为局部原点常在件内部）。 */
export function readPoint(
  params: Readonly<Record<string, unknown>>,
  key: string,
  fallback: [number, number, number],
): [number, number, number] {
  const value = params[key];
  if (value === undefined) return fallback;
  if (!Array.isArray(value) || value.length !== 3) {
    throw new SceneBakeError("props/param-invalid", `参数 ${key} 必须是 [x,y,z]`, { key, value });
  }
  const tuple = value.map((item) => Number(item));
  if (!tuple.every((item) => Number.isFinite(item))) {
    throw new SceneBakeError("props/param-invalid", `参数 ${key} 的分量必须是有限数字`, { key, value });
  }
  return [tuple[0], tuple[1], tuple[2]] as [number, number, number];
}

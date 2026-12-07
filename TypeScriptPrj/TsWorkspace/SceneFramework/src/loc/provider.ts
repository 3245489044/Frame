/**
 * LocProvider：把逻辑落点反解为具体落点。
 *
 * 契约：
 * - 同一个 (loc, ctx) 必须得到确定结果（L-2）；多落点必须显式返回数组。
 * - 未命中必须返回 ok=false 并给出诊断，禁止兜底或猜测坐标（L-5）。
 * - 视觉、碰撞、锚点共用同一个 resolver 结果，不做二次坐标推导。
 */

import type { Diagnostic } from "../diagnostics.js";
import type { Mat4 } from "../math/mat4.js";

/** 反解上下文。seed 用于过程化 provider 的确定性随机。 */
export interface LocContext {
  readonly seed?: number;
  readonly [key: string]: unknown;
}

/** 单个具体落点：世界矩阵 + 落点级参数。 */
export interface ResolvedPlacement {
  /** 落点 id；直接坐标的 loc 使用 loc 自身作为 id。 */
  id: string;
  loc: string;
  matrix: Mat4;
  params: Readonly<Record<string, unknown>>;
  tags: readonly string[];
}

export interface LocResolution {
  /** 是否至少产出一个落点。false 时 planner 不产出任何对象。 */
  ok: boolean;
  loc: string;
  placements: readonly ResolvedPlacement[];
  diagnostics: readonly Diagnostic[];
}

export interface LocProvider {
  resolve(loc: string, ctx?: LocContext): LocResolution;
}

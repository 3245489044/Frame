/**
 * sweep 参数读取与选项组装。
 *
 * 表面后处理（ripple/thickness/plates）不在这里：它属于装配期的表面后处理，
 * 由内容层 builder 追加；几何工厂只负责脊线扫掠本体。
 */

import { SceneBakeError } from "../../../errors.js";
import type { SweepOptions } from "../../shape/sweep.js";
import type { SweepWidthAxis } from "../../shape/types.js";
import { readNumber, ringSegments } from "./shared.js";
import { readSpine, readSweepRadii } from "./geometry.js";
import { readSection } from "./section.js";
import { readRingSpacing } from "./surface.js";

/**
 * `widthAxis`：把截面第二半径 `radii[1]` 钉在某个世界轴上。
 * 不写（或写 "auto"）时沿用平行移动标架，轴序会随脊线首切向翻转——
 * 同一份 `[rx,ry]` 在竖直脊线下 rx 是厚、在斜脊线下 rx 是宽，只能靠试。
 */
export function readWidthAxis(params: Readonly<Record<string, unknown>>): SweepWidthAxis | undefined {
  const value = params["widthAxis"];
  if (value === undefined || value === null || value === "auto") return undefined;
  if (value !== "x" && value !== "y" && value !== "z") {
    throw new SceneBakeError("props/param-invalid", `参数 widthAxis 必须是 "auto"|"x"|"y"|"z"，实际: ${String(value)}`, { value });
  }
  return value;
}

/** sweep 参数表 → `SweepOptions`。 */
export function sweepOptions(
  params: Readonly<Record<string, unknown>>,
): SweepOptions & { refine: number; sides: number; capStart: boolean; capEnd: boolean } {
  const spine = readSpine(params);
  return {
    refine: Math.round(readNumber(params, "refine", 2, 1, 6)),
    spine,
    radii: readSweepRadii(params, spine.length),
    sides: ringSegments("sweep", params),
    capStart: params["capStart"] !== false,
    capEnd: params["capEnd"] !== false,
    widthAxis: readWidthAxis(params),
    clampToSpine: params["clampToSpine"] === true,
    adaptive: params["adaptive"] === true,
    section: readSection(params),
    ringSpacing: readRingSpacing(params),
  };
}

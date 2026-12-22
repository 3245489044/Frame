/**
 * lathe 参数读取与选项组装。
 */

import { SceneBakeError } from "../../../errors.js";
import type { LatheOptions } from "../../shape/lathe.js";
import { readNumber, readOptionalSagitta, ringSegments } from "./shared.js";
import { readProfile } from "./geometry.js";
import { readPleats, readRingSpacing } from "./surface.js";

/** lathe 参数表 → `LatheOptions`（内容 builder 与几何工厂注入共用）。 */
export function latheOptions(
  params: Readonly<Record<string, unknown>>,
): LatheOptions & { refine: number } {
  const stationBudget = params["stationBudget"];
  if (stationBudget !== undefined && (typeof stationBudget !== "number" || !Number.isFinite(stationBudget) || stationBudget < 2)) {
    throw new SceneBakeError(
      "props/param-invalid",
      `参数 stationBudget 必须是 ≥2 的数字，实际: ${String(stationBudget)}`,
      { value: stationBudget },
    );
  }
  const arcStartDeg = readNumber(params, "arcStartDeg", 0, -360, 360);
  const arcLengthDeg = readNumber(params, "arcLengthDeg", 360, 5, 360);
  const pitch = readNumber(params, "pitch", 0, -100, 100);
  const refineSagitta = readOptionalSagitta(params);
  return {
    profile: readProfile(params),
    segments: ringSegments("lathe", params),
    refine: Math.round(readNumber(params, "refine", 2, 1, 6)),
    arcStartDeg,
    arcLengthDeg,
    arcStartEndDeg: readNumber(params, "arcStartEndDeg", arcStartDeg, -360, 360),
    arcLengthEndDeg: readNumber(params, "arcLengthEndDeg", arcLengthDeg, 5, 360),
    adaptive: params["adaptive"] === true,
    ...(typeof stationBudget === "number" ? { stationBudget: Math.round(stationBudget) } : {}),
    pleats: readPleats(params),
    ringSpacing: readRingSpacing(params),
    ...(pitch !== 0 ? { pitch } : {}),
    ...(refineSagitta === undefined ? {} : { refineSagitta }),
  };
}

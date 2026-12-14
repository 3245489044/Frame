/**
 * lathe 母线展开：采样站表 → 显式 `[[r, y], ...]`。
 *
 * 本模块只做参数展开，不构造 BufferGeometry；母线每行必须是两列 `[y, r]`。
 */

import { SceneBakeError } from "../../../errors.js";
import { sampleProfileObject } from "./sampler.js";

function invalid(key: string, message: string, detail?: Record<string, unknown>): never {
  throw new SceneBakeError("props/param-invalid", `${key}: ${message}`, detail ?? {});
}

/** 展开 lathe 的母线（控制点或段结构）→ 显式 `[[r, y], ...]`。 */
export function expandLatheProfile(
  params: Readonly<Record<string, unknown>>,
): Readonly<Record<string, unknown>> {
  const sampled = sampleProfileObject(params);
  if (!sampled) return params;
  if (sampled.width !== 2) {
    invalid("profile", "lathe 的母线每行必须是 [y,r]（两列）");
  }
  const profile: [number, number][] = sampled.values[0]!.map((r, index) => {
    if (!(r >= 0)) invalid("profile", `采样出负半径 ${r}`);
    return [r, sampled.params[index]!];
  });
  const { profile: _dropped, ...rest } = params as Record<string, unknown>;
  return { ...rest, profile };
}

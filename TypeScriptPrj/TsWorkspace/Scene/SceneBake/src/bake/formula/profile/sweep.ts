/**
 * sweep 剖面展开：采样站表 → 显式 spine + radii（与手写版同构）。
 *
 * 4 列 `[t, c, rx, rz]` 同时给出轴线上的偏移 c（脊线在另两轴上的位置）。
 * 本模块只做参数展开，不构造 BufferGeometry；展开后的参数与手写版逐字段同构，
 * 下游（几何工厂/缓存键/预算/门禁）完全无感。
 */

import { SceneBakeError } from "../../../errors.js";
import { sampleProfileObject } from "./sampler.js";

const AXIS_INDEX: Record<"x" | "y" | "z", 0 | 1 | 2> = { x: 0, y: 1, z: 2 };

function invalid(key: string, message: string, detail?: Record<string, unknown>): never {
  throw new SceneBakeError("props/param-invalid", `${key}: ${message}`, detail ?? {});
}

/** 展开 sweep 的剖面公式 → 显式 spine + radii（与手写版同构）。 */
export function expandSweepProfile(
  params: Readonly<Record<string, unknown>>,
): Readonly<Record<string, unknown>> {
  const sampled = sampleProfileObject(params);
  if (!sampled) return params;
  const { width } = sampled;
  if (width !== 3 && width !== 4) {
    invalid("profile", "sweep 的剖面每行必须是 [t,rx,rz] 或 [t,c,rx,rz]");
  }

  const rxValues = width === 4 ? sampled.values[1]! : sampled.values[0]!;
  const rzValues = width === 4 ? sampled.values[2]! : sampled.values[1]!;

  // 分工：`spine` 写成曲线对象时，路径由曲线层（`recipe/curveSpine.ts`）负责，
  // 这里只出**半径**。否则两层都会写 spine，谁后跑谁覆盖——那是最难查的一类形变。
  // 判据是「spine 不是数组」，与曲线层的判据一致（数组形态 = 手写点列）。
  const spineValue = params["spine"];
  const spineOwnedByCurve = spineValue !== undefined && spineValue !== null && !Array.isArray(spineValue) && typeof spineValue === "object";
  if (spineOwnedByCurve) {
    const radii: [number, number][] = rxValues.map((value, index) => {
      if (!(value > 0) || !(rzValues[index]! > 0)) {
        invalid("profile.points", `采样出非正半径（rx ${value} / rz ${rzValues[index]!}）`);
      }
      return [value, rzValues[index]!];
    });
    const { profile: _dropped, ...rest } = params as Record<string, unknown>;
    return { ...rest, radii };
  }

  const axisIndex = AXIS_INDEX[sampled.axis];
  const offsetAxis = sampled.axis === "y" ? 2 : 1;
  const spine: [number, number, number][] = [];
  const radii: [number, number][] = [];
  for (let s = 0; s < sampled.params.length; s++) {
    const point: [number, number, number] = [0, 0, 0];
    point[axisIndex] = sampled.params[s]!;
    // 另两轴：4 列时第一通道是「偏移 c」，落在与 axis 不同的第一个轴上（y 轴剖面 → z 偏移）。
    point[offsetAxis] = width === 4 ? sampled.values[0]![s]! : 0;
    const rx = rxValues[s]!;
    const rz = rzValues[s]!;
    if (!(rx > 0) || !(rz > 0)) invalid("profile.points", `采样出非正半径（rx ${rx} / rz ${rz}）`);
    spine.push(point);
    radii.push([rx, rz]);
  }
  const { profile: _dropped, ...rest } = params as Record<string, unknown>;
  return { ...rest, spine, radii };
}

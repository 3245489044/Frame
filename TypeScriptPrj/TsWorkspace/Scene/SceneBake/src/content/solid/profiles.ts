/**
 * 剖面预设族（内容层）。
 *
 * 配方只能声明点列或预设名，不能声明函数；所以"瓦楞""型钢""卷边"这类
 * 反复出现的截面必须在这里落成可 JSON 引用的名字，而不是让每份配方抄一遍点。
 *
 * 纪律：
 * - 每个预设只吃标量参数，产出闭合环 `P2[]`（必要时带孔环）；
 * - 未知预设/缺参数直接抛 `props/param-invalid`，不兜底成随便一个形状。
 */

import { circleProfile, rectProfile, ringProfile, type P2 } from "scene-framework-three";
import { SceneBakeError } from "../../errors.js";

export interface ResolvedProfile {
  readonly profile: P2[];
  readonly holes?: P2[][];
}

function invalid(key: string, message: string, detail: Record<string, unknown> = {}): never {
  throw new SceneBakeError("props/param-invalid", `${key}: ${message}`, { key, ...detail });
}

function readSpecNumber(spec: Record<string, unknown>, key: string, min: number, max: number): number {
  const value = spec[key];
  if (typeof value !== "number" || !Number.isFinite(value) || value < min || value > max) {
    invalid(`profile.${key}`, `必须是 ${min}..${max} 的数字，实际: ${String(value)}`, { value });
  }
  return value;
}

/**
 * 瓦楞板截面：X = 长度方向（-length/2..+length/2），Y = 板厚方向。
 * 外沿走"平-起-平-落"的梯形波，内沿整体偏移 thick 后反向闭合。
 * 沿 Z 挤出即为带瓦楞的整块侧板。
 */
function corrugationSpec(spec: Record<string, unknown>): P2[] {
  const length = readSpecNumber(spec, "length", 1e-3, 400);
  const period = readSpecNumber(spec, "period", 1e-3, 10);
  const wave = readSpecNumber(spec, "wave", 0, 1);
  const thick = readSpecNumber(spec, "thick", 1e-4, 1);
  const rise = typeof spec["rise"] === "number" ? (spec["rise"] as number) : 0.32;
  const fall = typeof spec["fall"] === "number" ? (spec["fall"] as number) : 0.68;

  const n = Math.max(2, Math.round(length / period));
  const step = length / n;
  const outer: P2[] = [];
  for (let i = 0; i < n; i++) {
    const x = -length / 2 + i * step;
    outer.push([x, 0], [x + step * rise, wave], [x + step * fall, wave], [x + step, 0]);
  }
  outer.push([length / 2, 0]);
  const inner = [...outer].reverse().map(([x, y]) => [x, y + thick] as P2);
  return [...outer, ...inner];
}

/** 把配方的 `profile` 字段解成闭合环（+ 可选孔环）。 */
export function resolveProfile(spec: unknown, key = "profile"): ResolvedProfile {
  if (Array.isArray(spec) && spec.length >= 3) {
    const points: P2[] = [];
    for (const point of spec) {
      if (!Array.isArray(point) || point.length !== 2
        || typeof point[0] !== "number" || typeof point[1] !== "number") {
        invalid(key, "点列必须是 [x, y] 数字对", { point });
      }
      points.push([point[0] as number, point[1] as number]);
    }
    return { profile: points };
  }

  if (!spec || typeof spec !== "object") {
    invalid(key, "需要点列或 {preset, ...}");
  }
  const preset = (spec as Record<string, unknown>)["preset"];
  if (typeof preset !== "string") invalid(key, "预设缺 preset 名");

  switch (preset) {
    case "corrugation":
      return { profile: corrugationSpec(spec as Record<string, unknown>) };
    case "rect": {
      const w = readSpecNumber(spec as Record<string, unknown>, "w", 1e-4, 400);
      const h = readSpecNumber(spec as Record<string, unknown>, "h", 1e-4, 400);
      const radius = readSpecNumber(
        { radius: (spec as Record<string, unknown>)["radius"] ?? 0 },
        "radius",
        0,
        Math.min(w, h) / 2,
      );
      return { profile: rectProfile(-w / 2, -h / 2, w / 2, h / 2, radius) };
    }
    case "circle": {
      const r = readSpecNumber(spec as Record<string, unknown>, "r", 1e-4, 200);
      const segs = Math.round(readSpecNumber(
        { segs: (spec as Record<string, unknown>)["segs"] ?? 16 }, "segs", 4, 64,
      ));
      return { profile: circleProfile(0, 0, r, segs) };
    }
    case "ring": {
      const r = readSpecNumber(spec as Record<string, unknown>, "r", 1e-4, 200);
      const inner = readSpecNumber(spec as Record<string, unknown>, "inner", 1e-4, r);
      const segs = Math.round(readSpecNumber(
        { segs: (spec as Record<string, unknown>)["segs"] ?? 16 }, "segs", 4, 64,
      ));
      const ring = ringProfile(0, 0, r, inner, segs);
      return { profile: ring.profile, holes: ring.holes };
    }
    default:
      invalid(key, `未知预设: ${preset}`, { preset });
  }
}

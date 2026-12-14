/**
 * 几何轮廓点列读取器（lathe 剖面 / sweep 脊线与半径 / 挤出轮廓）。
 *
 * 只做形态与数值校验，不做插值、不产几何。
 */

import { SceneBakeError } from "../../../errors.js";
import { readCurveSpec, sampleCurve } from "../../formula/curve.js";

/** 剖面点列 `[[半径, 高度], ...]`：≥2 点、≤64 点，半径 ≥ 0、高度有限。 */
export function readProfile(params: Readonly<Record<string, unknown>>): [number, number][] {
  const value = params["profile"];
  if (!Array.isArray(value) || value.length < 2) {
    throw new SceneBakeError("props/param-invalid", "参数 profile 必须是至少 2 个 [半径, 高度] 的数组", { value });
  }
  if (value.length > 64) {
    throw new SceneBakeError("props/param-invalid", `参数 profile 最多 64 点，实际 ${value.length}`, { value });
  }
  return value.map((point, index) => {
    if (!Array.isArray(point) || point.length !== 2) {
      throw new SceneBakeError("props/param-invalid", `profile[${index}] 必须是 [半径, 高度]`, { point });
    }
    const radius = Number(point[0]);
    const height = Number(point[1]);
    if (!Number.isFinite(radius) || radius < 0 || !Number.isFinite(height)) {
      throw new SceneBakeError("props/param-invalid", `profile[${index}] 半径必须 ≥ 0 且高度有限`, { point });
    }
    return [radius, height] as [number, number];
  });
}

/** 脊线点列 `[[x,y,z], ...]`：≥2 点、≤48 点，分量有限。 */
export function readSpine(params: Readonly<Record<string, unknown>>): [number, number, number][] {
  const value = params["spine"];
  if (!Array.isArray(value) || value.length < 2) {
    throw new SceneBakeError("props/param-invalid", "参数 spine 必须是至少 2 个 [x,y,z] 的数组", { value });
  }
  if (value.length > 48) {
    throw new SceneBakeError("props/param-invalid", `参数 spine 最多 48 点，实际 ${value.length}`, { value });
  }
  return value.map((point, index) => {
    if (!Array.isArray(point) || point.length !== 3) {
      throw new SceneBakeError("props/param-invalid", `spine[${index}] 必须是 [x,y,z]`, { point });
    }
    const tuple = point.map((item) => Number(item));
    if (!tuple.every((item) => Number.isFinite(item))) {
      throw new SceneBakeError("props/param-invalid", `spine[${index}] 分量必须是有限数字`, { point });
    }
    return [tuple[0], tuple[1], tuple[2]] as [number, number, number];
  });
}

/** 扫掠截面半径：标量（等圆）或与脊线等长的数字/`[rx,ry]` 数组。 */
export function readSweepRadii(
  params: Readonly<Record<string, unknown>>,
  stations: number,
): [number, number][] {
  const value = params["radii"];
  if (typeof value === "number") {
    if (!Number.isFinite(value) || value <= 0) {
      throw new SceneBakeError("props/param-invalid", "参数 radii 必须为正数", { value });
    }
    return Array.from({ length: stations }, () => [value, value] as [number, number]);
  }
  if (!Array.isArray(value) || value.length !== stations) {
    throw new SceneBakeError(
      "props/param-invalid",
      `参数 radii 必须是正数或长度 ${stations}（等于脊线点数）的数组`,
      { value },
    );
  }
  return value.map((item, index) => {
    if (typeof item === "number") {
      if (!Number.isFinite(item) || item <= 0) {
        throw new SceneBakeError("props/param-invalid", `radii[${index}] 必须为正数`, { item });
      }
      return [item, item] as [number, number];
    }
    if (Array.isArray(item) && item.length === 2) {
      const tuple = item.map((entry) => Number(entry));
      if (tuple.every((entry) => Number.isFinite(entry) && entry > 0)) {
        return [tuple[0], tuple[1]] as [number, number];
      }
    }
    throw new SceneBakeError("props/param-invalid", `radii[${index}] 必须是正数或 [rx,ry]`, { item });
  });
}

/** 挤出轮廓点列：[[x,y],...]，≥3 点，坐标有限；孔环留待第二版。 */
export function readOutline(params: Readonly<Record<string, unknown>>): [number, number][] {
  const raw = params["outline"];
  // 段写法（`{kind:"segments", start, segments}`）：轮廓天然**闭合**，末尾自动补回起点，
  // 所以圆角矩形只需写 4 条直线 + 4 段圆弧，而不是几十个手抄点。
  if (raw !== null && typeof raw === "object" && !Array.isArray(raw)) {
    const record = raw as Record<string, unknown>;
    if (record["kind"] === "segments") {
      const spec = readCurveSpec(record, "outline");
      if (!spec || spec.kind !== "segments") {
        throw new SceneBakeError("props/param-invalid", "outline.kind 为 segments 但段结构缺失", { value: raw });
      }
      const rows = sampleCurve(spec);
      const width = rows[0]!.length;
      if (width !== 2) {
        throw new SceneBakeError("props/param-invalid", `outline 段每行必须是 [x,y]，实际 ${width} 列`, { value: raw });
      }
      const points: [number, number][] = rows.map((row) => [row[0]!, row[1]!]);
      const first = points[0]!;
      const last = points[points.length - 1]!;
      if (Math.hypot(last[0] - first[0], last[1] - first[1]) > 1e-9) points.push([first[0], first[1]]);
      else points.pop();
      if (points.length < 3) {
        throw new SceneBakeError("props/param-invalid", `outline 段采出 ${points.length} 点，不足 3 点`, { value: raw });
      }
      if (points.length > 128) {
        throw new SceneBakeError("props/param-invalid", `参数 outline 最多 128 点，实际 ${points.length}`, { value: raw });
      }
      return points;
    }
  }
  const value = raw;
  if (!Array.isArray(value) || value.length < 3) {
    throw new SceneBakeError("props/param-invalid", "参数 outline 必须是至少 3 个 [x,y] 的数组，或 {kind:\"segments\",...}", { value });
  }
  if (value.length > 128) {
    throw new SceneBakeError("props/param-invalid", `参数 outline 最多 128 点，实际 ${value.length}`, { value });
  }
  return value.map((point, index) => {
    if (!Array.isArray(point) || point.length !== 2) {
      throw new SceneBakeError("props/param-invalid", `outline[${index}] 必须是 [x,y]`, { point });
    }
    const x = Number(point[0]);
    const y = Number(point[1]);
    if (!Number.isFinite(x) || !Number.isFinite(y)) {
      throw new SceneBakeError("props/param-invalid", `outline[${index}] 分量必须是有限数字`, { point });
    }
    return [x, y] as [number, number];
  });
}

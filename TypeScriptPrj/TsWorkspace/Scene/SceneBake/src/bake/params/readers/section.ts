/**
 * 截面轮廓（section）读取器。
 *
 * 缺省返回 `undefined`（= 椭圆、两侧同半径，走历史路径逐位不变）。四项都可单写：
 * `{power: 2.6}` 就是「方中带圆」，`{front: 1.08, back: 0.94}` 就是「胸挺背平」。
 * 越界一律 `props/param-invalid`，不静默钳制——形变参数被悄悄夹住最难查。
 */

import { SceneBakeError } from "../../../errors.js";
import type { SectionCoefficient, SectionOutline } from "../../shape/types.js";

/**
 * 截面系数：数字（范围校验）/ 数字数组（逐站）/ `[[t, value], …]` 点列（t 严格递增 0..1）。
 * 三种形态在这里一次校验完，几何层只负责按脊线弧长求值。
 */
export function readCoefficient(value: unknown, label: string, min: number, max: number): SectionCoefficient {
  const check = (entry: unknown, where: string): number => {
    if (typeof entry !== "number" || !Number.isFinite(entry) || entry < min || entry > max) {
      throw new SceneBakeError("props/param-invalid", `${where} 必须是 ${min}..${max} 的数字，实际: ${String(entry)}`, {
        value: entry,
      });
    }
    return entry;
  };
  if (!Array.isArray(value)) return check(value, label);
  if (value.length < 2 || value.length > 48) {
    throw new SceneBakeError("props/param-invalid", `${label} 数组长度必须是 2..48，实际: ${value.length}`, { value });
  }
  if (Array.isArray(value[0])) {
    let previous = -Infinity;
    return value.map((knot, index) => {
      if (!Array.isArray(knot) || knot.length !== 2) {
        throw new SceneBakeError("props/param-invalid", `${label}[${index}] 必须是 [t, value]`, { value: knot });
      }
      const rawT = knot[0];
      if (typeof rawT !== "number" || !Number.isFinite(rawT) || rawT < 0 || rawT > 1) {
        throw new SceneBakeError("props/param-invalid", `${label}[${index}].t 必须是 0..1 的数字`, { value: knot });
      }
      if (!(rawT > previous)) {
        throw new SceneBakeError("props/param-invalid", `${label} 的 t 必须严格递增（第 ${index} 项）`, { value: knot });
      }
      previous = rawT;
      return [rawT, check(knot[1], `${label}[${index}].value`)] as [number, number];
    });
  }
  return value.map((entry, index) => check(entry, `${label}[${index}]`));
}

/**
 * 环向谐波项 `[[k, 宽轴幅度, 厚轴幅度, 相位], …]`（`[k, 幅度]` = 两轴同幅、相位 0）。
 *
 * 写法取「短数组」而不是命名对象：一条通道只有几个数，写成对象会让配方里
 * 一条头母线的 section 膨胀成几百字符，反而看不出形状。
 */
function readSectionHarmonics(raw: unknown): SectionOutline["harmonics"] | undefined {
  if (raw === undefined || raw === null) return undefined;
  if (!Array.isArray(raw)) {
    throw new SceneBakeError("props/param-invalid", "参数 section.harmonics 必须是 [[k, 幅度], …]", { value: raw });
  }
  if (raw.length > 8) {
    throw new SceneBakeError("props/param-invalid", `参数 section.harmonics 最多 8 项，实际: ${raw.length}`, { value: raw });
  }
  return raw.map((entry, index) => {
    if (!Array.isArray(entry) || entry.length < 2 || entry.length > 4) {
      throw new SceneBakeError(
        "props/param-invalid",
        `section.harmonics[${index}] 必须是 [k, 幅度] / [k, 宽轴幅度, 厚轴幅度] / [k, 宽轴幅度, 厚轴幅度, 相位]`,
        { value: entry },
      );
    }
    const label = `section.harmonics[${index}]`;
    const k = Math.round(readCoefficient(entry[0], `${label}.k`, 1, 8) as number);
    const amplitudeX = readCoefficient(entry[1], `${label}.amplitudeX`, -0.6, 0.6);
    const amplitudeZ = entry[2] === undefined ? amplitudeX : readCoefficient(entry[2], `${label}.amplitudeZ`, -0.6, 0.6);
    const phase = entry[3] === undefined ? 0 : readCoefficient(entry[3], `${label}.phase`, -360, 360);
    return { k, amplitudeX, amplitudeZ, phase };
  });
}

/** 读截面轮廓 `section`；缺省/平凡椭圆返回 `undefined`。 */
export function readSection(params: Readonly<Record<string, unknown>>): SectionOutline | undefined {
  const raw = params["section"];
  if (raw === undefined || raw === null) return undefined;
  if (typeof raw !== "object" || Array.isArray(raw)) {
    throw new SceneBakeError("props/param-invalid", `参数 section 必须是 {power, front, back, ref} 对象`, {
      value: raw,
    });
  }
  const record = raw as Record<string, unknown>;

  /** 标量 / 逐站数组 / `[t, value]` 点列，形态与数值域都由 `readCoefficient` 一次校验。 */
  const series = (key: "power" | "front" | "back", fallback: number, min: number, max: number) => {
    const value = record[key];
    if (value === undefined) return fallback;
    return readCoefficient(value, `section.${key}`, min, max);
  };
  const power = series("power", 2, 2, 10);
  const front = series("front", 1, 0.3, 3);
  const back = series("back", 1, 0.3, 3);
  const harmonics = readSectionHarmonics(record["harmonics"]);
  const refValue = record["ref"] ?? "+z";
  const allowed = ["+x", "-x", "+y", "-y", "+z", "-z"] as const;
  if (typeof refValue !== "string" || !(allowed as readonly string[]).includes(refValue)) {
    throw new SceneBakeError("props/param-invalid", `参数 section.ref 只能是 ${allowed.join(" / ")}，实际: ${String(refValue)}`, {
      value: refValue,
    });
  }
  return { power, front, back, ref: refValue as SectionOutline["ref"], ...(harmonics ? { harmonics } : {}) };
}

/**
 * 剖面公式的类型定义与参数校验（schema 层）。
 *
 * 职责边界：本模块只做 `Record<string, unknown>` → `ProfileFormula` 的读取、钳制与报错，
 * 不做插值、选站或几何展开。插值内核在 `math/`，采样与展开在同目录 sampler/sweep/lathe。
 */

import { SceneBakeError } from "../../../errors.js";
import type { ProfileMethod } from "../../shapeKernel.js";

/** 一行控制点：`[t, r]` / `[t, rx, rz]` / `[t, c, rx, rz]`。 */
export type ProfileRow = readonly number[];

export interface ProfileFormula {
  /** 自变量轴（默认 y）。 */
  readonly axis: "x" | "y" | "z";
  /** 控制点，自变量必须严格递增。 */
  readonly points: readonly ProfileRow[];
  /**
   * 插值方法（默认 `monotone`）。
   *
   * - `monotone`：Fritsch–Carlson 单调三次，保形不过冲，但只到 C1——二阶导在每个站点跳，
   *   视觉上就是「颌线一节一节」（实测 9 站 7 处跳变，最坏 30 倍）。
   * - `spline`：三次样条（自然边界），C2，曲率连续，允许局部极值（肌肉/腰窝靠它表达）；
   *   数学在 C# `Plate.Shape` 里，经 WASM 调用，TypeScript 不重写。
   */
  readonly method: ProfileMethod;
  /**
   * 采样站数（含两端）。给 `maxSagitta` 时它变成**站数上限**（缺省 48）。
   */
  readonly samples: number;
  /**
   * 弦高容限（米）：按几何误差挑站位置，而不是均匀取点。
   *
   * 剖面过去只能给「几站」，站距一样，于是肘部/颈口这类高曲率段永远被削成直棱、
   * 直段又白给站。给容限后站数由曲率决定：容限 0.2 mm 的意义是「任何一段的折线偏离
   * 真实母线都不超过 0.2 mm」，与站数无关。见 `bake/tolerance.ts`。
   */
  readonly maxSagitta?: number;
  /**
   * 沿母线参数 `t` 的最大站距（t 的步长，0–1 归一化）。
   *
   * `maxSagitta` 只管「曲线别失真」，管不了「每几毫米得有一个顶点」——两者是不同的需求：
   * 一段几乎笔直的母线（弦高 ≈ 0）用 3 站就够画圆了，但**浮雕核的支撑边界**落在
   * 3 站的间距里就无处兑现，顶点直接跨过边界，正脸上留下一道硬折痕。
   *
   * 也就是说：`maxSagitta` 是**几何精度**规格，`maxSpacing` 是**采样分辨率**规格。
   * 需要做表面起伏（`relief`）的部件必须给 `maxSpacing`，值 = 最窄起伏的支撑宽度 / 3：
   * 支撑 6 mm 的起伏要求站距 ≤ 2 mm，头高 199 mm 即 `maxSpacing ≈ 0.01`。
   *
   * 与 `maxStations` 冲突时显式失败，不静默降级——交一个比规格粗的网格比报错更糟。
   */
  readonly maxSpacing?: number;
  /** 容限模式的站数上限（= `samples`）。 */
  readonly maxStations: number;
}

/**
 * 母线纵向采样的上限。
 *
 * 原先是硬编码 48（与 `curve.ts` 的 `MAX_SAMPLES` 各写一份，值还不一样）。
 * 但「控制点数」和「采样数」是两件事：控制点表达**整体轮廓**（16 点够），
 * 采样数决定**浮雕核的支撑边界能不能被兑现**。compact 核在边界处 C² 连续，
 * 采样不足时顶点直接跨过边界，正脸上会留下一条条硬折痕（实测唇/鼻下/颏/颊四条）。
 * 2.5 mm 站距需要 80 站（头高 199 mm），48 站只有 4.1 mm，压不下去。
 * 放宽到 96 与 `curve.ts` 的 64 一同作为上限；三角数由门禁 `budget-triangles` 兜底。
 */
export const MAX_PROFILE_SAMPLES = 96;

function invalid(key: string, message: string, detail?: Record<string, unknown>): never {
  throw new SceneBakeError("props/param-invalid", `${key}: ${message}`, detail ?? {});
}

/** 读取并校验剖面公式；不是对象形态（即手写数组形态）时返回 null，交由旧路径处理。 */
export function readProfileFormula(
  params: Readonly<Record<string, unknown>>,
  key = "profile",
): ProfileFormula | null {
  const value = params[key];
  if (value === undefined || value === null || Array.isArray(value)) return null;
  if (typeof value !== "object") invalid(key, "必须是 {points, samples} 对象或点数组");

  const record = value as Record<string, unknown>;
  const rawPoints = record["points"];
  if (!Array.isArray(rawPoints) || rawPoints.length < 2) invalid(`${key}.points`, "至少 2 个控制点");
  if (rawPoints.length > 16) invalid(`${key}.points`, `最多 16 个控制点，实际 ${rawPoints.length}`);

  const widths = new Set<number>();
  const points: ProfileRow[] = rawPoints.map((row, index) => {
    if (!Array.isArray(row) || row.length < 2 || row.length > 4) {
      invalid(`${key}.points[${index}]`, "每行必须是 [t,r] / [t,rx,rz] / [t,c,rx,rz]");
    }
    const numbers = row.map((item) => Number(item));
    if (!numbers.every((item) => Number.isFinite(item))) {
      invalid(`${key}.points[${index}]`, "分量必须是有限数字");
    }
    widths.add(numbers.length);
    return numbers as ProfileRow;
  });
  if (widths.size !== 1) invalid(`${key}.points`, "所有行必须同宽（2 / 3 / 4 列）");

  const samples = Math.round(Number(record["samples"] ?? 0));
  const sagittaRaw = record["maxSagitta"];
  let maxSagitta: number | undefined;
  if (sagittaRaw !== undefined && sagittaRaw !== null) {
    if (typeof sagittaRaw !== "number" || !Number.isFinite(sagittaRaw) || sagittaRaw <= 0 || sagittaRaw > 0.05) {
      invalid(`${key}.maxSagitta`, `必须在 (0, 0.05] 米内，实际 ${String(sagittaRaw)}`);
    }
    maxSagitta = sagittaRaw;
  }
  let stationCap = samples;
  if (maxSagitta === undefined) {
    if (!Number.isFinite(samples) || samples < 2 || samples > MAX_PROFILE_SAMPLES) {
      invalid(`${key}.samples`, `采样数必须在 [2,${MAX_PROFILE_SAMPLES}]，实际 ${String(record["samples"])}`);
    }
  } else if (record["samples"] === undefined) {
    // 容限模式：`samples` 只是上限，缺省取历史最大值，语义不丢。
    stationCap = MAX_PROFILE_SAMPLES;
  } else if (!Number.isFinite(samples) || samples < 2 || samples > MAX_PROFILE_SAMPLES) {
    invalid(`${key}.samples`, `站数上限必须在 [2,${MAX_PROFILE_SAMPLES}]，实际 ${String(record["samples"])}`);
  }

  const axisValue = record["axis"] ?? "y";
  if (axisValue !== "x" && axisValue !== "y" && axisValue !== "z") {
    invalid(`${key}.axis`, `只能是 x/y/z，实际 ${String(axisValue)}`);
  }

  const methodRaw = record["method"] ?? "monotone";
  if (methodRaw !== "monotone" && methodRaw !== "spline") {
    invalid(`${key}.method`, `只能是 monotone / spline，实际 ${String(methodRaw)}`);
  }
  const method: ProfileMethod = methodRaw;

  const spacingRaw = record["maxSpacing"];
  let maxSpacing: number | undefined;
  if (spacingRaw !== undefined && spacingRaw !== null) {
    if (typeof spacingRaw !== "number" || !Number.isFinite(spacingRaw) || spacingRaw <= 0 || spacingRaw > 0.25) {
      invalid(`${key}.maxSpacing`, `必须在 (0, 0.25] 内（母线参数的步长），实际 ${String(spacingRaw)}`);
    }
    maxSpacing = spacingRaw;
  }

  for (let index = 1; index < points.length; index++) {
    if (!(points[index]![0]! > points[index - 1]![0]!)) {
      invalid(`${key}.points[${index}].t`, "自变量必须严格递增（剖面不能回头）");
    }
  }
  return {
    axis: axisValue,
    points,
    method,
    samples: maxSagitta === undefined ? samples : stationCap,
    ...(maxSagitta === undefined ? {} : { maxSagitta }),
    ...(maxSpacing === undefined ? {} : { maxSpacing }),
    maxStations: maxSagitta === undefined ? samples : stationCap,
  };
}

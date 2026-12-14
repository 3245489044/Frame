/**
 * 表面后处理读取器：ripple / plates / pleats / 布板 sections / warp / 环向取点档位。
 *
 * 这里只做形状校验；分段系数在变形层用 `piecewiseLinear` 求值，不实现算法。
 */

import { SceneBakeError } from "../../../errors.js";
import type { RippleOptions, PlateOptions } from "../../post/surface.js";
import type { PanelOutline, PanelPleatsOptions, PanelSection } from "../../shape/panel.js";
import type { WarpOptions, WarpAxis } from "../../post/warp.js";
import type { RingSpacing } from "../../shape/types.js";
import { readNumber } from "./shared.js";

/**
 * `ripple`：沿法线的正弦位移。写成对象是为了三个量各自可调——幅度管褶深、周期数管褶
 * 的条数（沿 U 一圈）、相位用来让同一参数的多件错开（否则并排的两片布褶完全同步，一眼假）。
 */
export function readRipple(params: Readonly<Record<string, unknown>>): RippleOptions | undefined {
  const value = params["ripple"];
  if (value === undefined || value === null) return undefined;
  if (typeof value !== "object" || Array.isArray(value)) {
    throw new SceneBakeError("props/param-invalid", `参数 ripple 必须是 {amplitude,cycles} 对象，实际: ${String(value)}`, { value });
  }
  const record = value as Record<string, unknown>;
  const amplitude = record["amplitude"];
  const cycles = record["cycles"];
  if (typeof amplitude !== "number" || !Number.isFinite(amplitude) || amplitude <= 0 || amplitude > 0.2) {
    throw new SceneBakeError("props/param-invalid", `ripple.amplitude 必须在 (0,0.2]，实际: ${String(amplitude)}`, { value: amplitude });
  }
  if (typeof cycles !== "number" || !Number.isFinite(cycles) || cycles < 1 || cycles > 48) {
    throw new SceneBakeError("props/param-invalid", `ripple.cycles 必须在 [1,48]，实际: ${String(cycles)}`, { value: cycles });
  }
  const phase = record["phase"];
  if (phase !== undefined && (typeof phase !== "number" || !Number.isFinite(phase) || phase < 0 || phase > 1)) {
    throw new SceneBakeError("props/param-invalid", `ripple.phase 必须在 [0,1]，实际: ${String(phase)}`, { value: phase });
  }
  return { amplitude, cycles, phase: typeof phase === "number" ? phase : 0 };
}

/**
 * `plates`：沿 V 把曲面切成分片甲乙壳。参数写对象是因为四个量互相牵制——
 * 片数决定读作 3 段还是 6 段，`thickness` 决定片边厚度，`gap` 决定缝有多宽（缝太窄
 * 成壳后两条环带会贴死，读不出分片），`step` 决定下层压上层的层差量。
 */
export function readPlates(params: Readonly<Record<string, unknown>>): PlateOptions | undefined {
  const value = params["plates"];
  if (value === undefined || value === null) return undefined;
  if (typeof value !== "object" || Array.isArray(value)) {
    throw new SceneBakeError("props/param-invalid", `参数 plates 必须是 {bands,thickness} 对象，实际: ${String(value)}`, { value });
  }
  const record = value as Record<string, unknown>;
  const bands = record["bands"];
  const thickness = record["thickness"];
  if (typeof bands !== "number" || !Number.isFinite(bands) || bands < 2 || bands > 24) {
    throw new SceneBakeError("props/param-invalid", `plates.bands 必须在 [2,24]，实际: ${String(bands)}`, { value: bands });
  }
  if (typeof thickness !== "number" || !Number.isFinite(thickness) || thickness <= 0 || thickness > 0.2) {
    throw new SceneBakeError("props/param-invalid", `plates.thickness 必须在 (0,0.2]，实际: ${String(thickness)}`, { value: thickness });
  }
  const gap = record["gap"];
  if (gap !== undefined && (typeof gap !== "number" || !Number.isFinite(gap) || gap < 0 || gap > 0.2)) {
    throw new SceneBakeError("props/param-invalid", `plates.gap 必须在 [0,0.2]，实际: ${String(gap)}`, { value: gap });
  }
  const step = record["step"];
  if (step !== undefined && (typeof step !== "number" || !Number.isFinite(step) || step < 0 || step > 0.05)) {
    throw new SceneBakeError("props/param-invalid", `plates.step 必须在 [0,0.05]，实际: ${String(step)}`, { value: step });
  }
  return {
    bands: Math.round(bands),
    thickness,
    inset: typeof gap === "number" ? gap : 0.02,
    step: typeof step === "number" ? step : 0,
  };
}

/**
 * `pleats`：沿方位角对**半径**做正弦加减，改变的是截面形状（读作褶）。
 *
 * 与 `ripple` 的分工：`ripple` 沿顶点法线位移，管「布面起伏」；`pleats` 直接改截面半径，
 * 管「有几条褶」。早先让 `ripple` 同时扛这两件事，于是发盖的 `cycles 11` 读成梳齿、
 * 外套的 `cycles 9` 读成窗帘——一个字段两个语义，参数必然互相冲突。
 */
export function readPleats(params: Readonly<Record<string, unknown>>): PanelPleatsOptions | undefined {
  const value = params["pleats"];
  if (value === undefined || value === null) return undefined;
  if (typeof value !== "object" || Array.isArray(value)) {
    throw new SceneBakeError("props/param-invalid", `参数 pleats 必须是 {count,depth} 对象，实际: ${String(value)}`, {
      value,
    });
  }
  const record = value as Record<string, unknown>;
  const count = record["count"];
  const depth = record["depth"];
  if (typeof count !== "number" || !Number.isFinite(count) || count < 1 || count > 48) {
    throw new SceneBakeError("props/param-invalid", `pleats.count 必须在 [1,48]，实际: ${String(count)}`, { count });
  }
  if (typeof depth !== "number" || !Number.isFinite(depth) || depth < 0 || depth > 0.2) {
    throw new SceneBakeError("props/param-invalid", `pleats.depth 必须在 [0,0.2]，实际: ${String(depth)}`, { depth });
  }
  return { count: Math.round(count), depth };
}

/**
 * 布板截面轮廓 `outline`：`{power, side, front, back}`。
 *
 * 缺省返回 `undefined`（圆弧，历史字节不变）。拼成一件外套的多片**必须给同一组值**：
 * 侧缝（±90°）处的缩放退化成 `(front+back)/2`，各片一致才不会开口。
 */
export function readPanelOutline(params: Readonly<Record<string, unknown>>): PanelOutline | undefined {
  const raw = params["outline"];
  if (raw === undefined || raw === null) return undefined;
  if (typeof raw !== "object" || Array.isArray(raw)) {
    throw new SceneBakeError("props/param-invalid", `参数 outline 必须是 {power, side, front, back} 对象`, {
      value: raw,
    });
  }
  const record = raw as Record<string, unknown>;
  const power = readNumber(record, "power", 2, 2, 6);
  const side = readNumber(record, "side", 1, 0.3, 3);
  const front = readNumber(record, "front", 1, 0.3, 3);
  const back = readNumber(record, "back", 1, 0.3, 3);
  if (power === 2 && side === 1 && front === 1 && back === 1) return undefined;
  return { power, side, front, back };
}

/** `sections`：布板逐站剖面 `[{t,r,arc?}]`，2..48 站。 */
export function readPanel(params: Readonly<Record<string, unknown>>): PanelSection[] {
  const value = params["sections"];
  if (!Array.isArray(value) || value.length < 2) {
    throw new SceneBakeError("props/param-invalid", "参数 sections 必须是至少 2 个 {t,r,arc} 的数组", { value });
  }
  if (value.length > 48) {
    throw new SceneBakeError("props/param-invalid", `参数 sections 最多 48 站，实际 ${value.length}`, { value });
  }
  return value.map((row, index) => {
    if (!row || typeof row !== "object" || Array.isArray(row)) {
      throw new SceneBakeError("props/param-invalid", `sections[${index}] 必须是 {t,r,arc} 对象`, { row });
    }
    const record = row as Record<string, unknown>;
    const t = Number(record["t"]);
    const r = Number(record["r"]);
    if (!Number.isFinite(t) || t < 0 || t > 1) {
      throw new SceneBakeError("props/param-invalid", `sections[${index}].t 必须在 0..1，实际: ${String(record["t"])}`, {
        row,
      });
    }
    if (!Number.isFinite(r) || r <= 0) {
      throw new SceneBakeError("props/param-invalid", `sections[${index}].r 必须为正，实际: ${String(record["r"])}`, {
        row,
      });
    }
    const arc = record["arc"];
    if (arc === undefined) return { t, r };
    if (!Array.isArray(arc) || arc.length !== 2) {
      throw new SceneBakeError("props/param-invalid", `sections[${index}].arc 必须是 [起始,跨度]`, { arc });
    }
    const start = Number(arc[0]);
    const span = Number(arc[1]);
    if (!Number.isFinite(start) || start < -360 || start > 360 || !Number.isFinite(span) || span < 5 || span > 360) {
      throw new SceneBakeError("props/param-invalid", `sections[${index}].arc 必须是 [−360..360, 5..360]`, { arc });
    }
    return { t, r, arc: [start, span] as [number, number] };
  });
}

/**
 * `ringSpacing`：环上取点档位，`angle`（默认，读成 `undefined`）/ `arc` / `chord`。
 *
 * 三档的差别是**目标量**：参数角等分 / 弧长等分 / 弦长等分。取点表内核是
 * `buildArcAngleLut` 与 `buildChordAngleLut`（`shape/ringSpacing.ts`），`sweep` / `lathe` 共用。
 */
export function readRingSpacing(params: Readonly<Record<string, unknown>>): RingSpacing | undefined {
  const value = params["ringSpacing"];
  if (value === undefined || value === "angle") return undefined;
  if (value === "arc" || value === "chord") return value;
  throw new SceneBakeError(
    "props/param-invalid",
    `参数 ringSpacing 只能是 angle / arc / chord，实际: ${String(value)}`,
    { value },
  );
}

/**
 * `warp`：沿轴的半径函数 + 局部推心（通用变形，见 `bake/warp.ts`）。
 * 此处只做形状校验；分段系数在变形层用 `piecewiseLinear` 求值。
 */
export function readWarp(params: Readonly<Record<string, unknown>>): WarpOptions | undefined {
  const value = params["warp"];
  if (value === undefined || value === null) return undefined;
  if (typeof value !== "object" || Array.isArray(value)) {
    throw new SceneBakeError("props/param-invalid", `参数 warp 必须是 {axis,f,tip} 对象，实际: ${String(value)}`, {
      value,
    });
  }
  const record = value as Record<string, unknown>;
  const axis = record["axis"];
  if (axis !== "x" && axis !== "y" && axis !== "z") {
    throw new SceneBakeError("props/param-invalid", `warp.axis 必须是 "x"|"y"|"z"，实际: ${String(axis)}`, { axis });
  }
  const fRaw = record["f"];
  let f: readonly (readonly [number, number])[] | undefined;
  if (fRaw !== undefined) {
    if (!Array.isArray(fRaw) || fRaw.length < 2) {
      throw new SceneBakeError("props/param-invalid", "warp.f 必须是至少 2 个 [t,k] 的数组", { f: fRaw });
    }
    f = fRaw.map((row, index) => {
      if (!Array.isArray(row) || row.length !== 2) {
        throw new SceneBakeError("props/param-invalid", `warp.f[${index}] 必须是 [t,k]`, { row });
      }
      const t = Number(row[0]);
      const k = Number(row[1]);
      if (!Number.isFinite(t) || t < 0 || t > 1 || !Number.isFinite(k) || k <= 0) {
        throw new SceneBakeError("props/param-invalid", `warp.f[${index}] 必须是 t∈[0,1]、k>0`, { row });
      }
      return [t, k] as [number, number];
    });
  }
  const tipRaw = record["tip"];
  let tip: WarpOptions["tip"];
  if (tipRaw !== undefined) {
    if (typeof tipRaw !== "object" || Array.isArray(tipRaw)) {
      throw new SceneBakeError("props/param-invalid", "warp.tip 必须是 {axis,at,depth,extent}", { tip: tipRaw });
    }
    const tipRecord = tipRaw as Record<string, unknown>;
    const tipAxis = tipRecord["axis"] as WarpAxis;
    const at = Number(tipRecord["at"]);
    const depth = Number(tipRecord["depth"]);
    const extent = tipRecord["extent"] === undefined ? 0.15 : Number(tipRecord["extent"]);
    if (tipAxis !== "x" && tipAxis !== "y" && tipAxis !== "z") {
      throw new SceneBakeError("props/param-invalid", `warp.tip.axis 必须是 "x"|"y"|"z"，实际: ${String(tipAxis)}`, {
        tipRaw,
      });
    }
    if (!Number.isFinite(at) || at < 0 || at > 1 || !Number.isFinite(depth) || Math.abs(depth) > 0.3) {
      throw new SceneBakeError("props/param-invalid", "warp.tip 需要 at∈[0,1] 与 |depth|≤0.3", { tip: tipRaw });
    }
    if (!Number.isFinite(extent) || extent < 0.01 || extent > 0.5) {
      throw new SceneBakeError("props/param-invalid", "warp.tip.extent 必须在 [0.01,0.5]", { tip: tipRaw });
    }
    tip = { axis: tipAxis, at, depth, extent };
  }
  if (!f && !tip && record["tips"] === undefined) {
    throw new SceneBakeError("props/param-invalid", "warp 至少要给 f 或 tip（否则不变形）", { warp: record });
  }
  const tipsRaw = record["tips"];
  let tips: WarpOptions["tips"];
  if (tipsRaw !== undefined) {
    if (!Array.isArray(tipsRaw) || tipsRaw.length === 0) {
      throw new SceneBakeError("props/param-invalid", "warp.tips 必须是非空数组", { tips: tipsRaw });
    }
    tips = tipsRaw.map((row, index) => {
      if (typeof row !== "object" || row === null || Array.isArray(row)) {
        throw new SceneBakeError("props/param-invalid", `warp.tips[${index}] 必须是 {axis,at,depth,extent}`, { row });
      }
      const rec = row as Record<string, unknown>;
      const itemAxis = rec["axis"] as WarpAxis;
      const at = Number(rec["at"]);
      const depth = Number(rec["depth"]);
      const extent = rec["extent"] === undefined ? 0.15 : Number(rec["extent"]);
      if (itemAxis !== "x" && itemAxis !== "y" && itemAxis !== "z") {
        throw new SceneBakeError("props/param-invalid", `warp.tips[${index}].axis 必须是 "x"|"y"|"z"`, { row });
      }
      if (!Number.isFinite(at) || at < 0 || at > 1 || !Number.isFinite(depth) || Math.abs(depth) > 0.3) {
        throw new SceneBakeError("props/param-invalid", `warp.tips[${index}] 需要 at∈[0,1] 与 |depth|≤0.3`, { row });
      }
      if (!Number.isFinite(extent) || extent < 0.01 || extent > 0.5) {
        throw new SceneBakeError("props/param-invalid", `warp.tips[${index}].extent 必须在 [0.01,0.5]`, { row });
      }
      return { axis: itemAxis, at, depth, extent };
    });
  }
  return { axis, f, tip, tips };
}

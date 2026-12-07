/**
 * kind 参数表：把配方里的可序列化参数读成烘焙层选项对象。
 *
 * 只做「读取 + 校验 + 归一化」，不产几何：
 * - 内容层（`content/props/*`）的 builder 与几何工厂注入（`bake/adapter.ts`）
 *   共用同一份参数表，避免两侧各解析一遍导致参数口径分叉；
 * - 未知/越界参数直接抛 `props/param-invalid`，不静默兜底成默认值；
 * - 选项对象只含数字/数组，可 JSON 往返（几何工厂契约 `GeometryFactoryFn` 用）。
 */

import { SceneBakeError } from "../errors.js";
import type { RippleOptions, PlateOptions } from "./surface.js";
import type { LatheOptions, SweepOptions, SweepWidthAxis } from "./geometry.js";
import type { PanelSection, PanelPleatsOptions } from "./panel.js";
import type { WarpOptions, WarpAxis } from "./warp.js";

/** 数字参数：缺省回落，越界/非有限直接拒绝。 */
export function readNumber(
  params: Readonly<Record<string, unknown>>,
  key: string,
  fallback: number,
  min: number,
  max: number,
): number {
  const value = params[key];
  if (value === undefined) return fallback;
  if (typeof value !== "number" || !Number.isFinite(value) || value < min || value > max) {
    throw new SceneBakeError(
      "props/param-invalid",
      `参数 ${key} 必须是 ${min}..${max} 的数字，实际: ${String(value)}`,
      { key, value },
    );
  }
  return value;
}

/** 尺寸：正标量或三元正数组。 */
export function readSize(
  params: Readonly<Record<string, unknown>>,
  key: string,
  fallback: [number, number, number],
): [number, number, number] {
  const value = params[key];
  if (value === undefined) return fallback;
  if (typeof value === "number" && Number.isFinite(value) && value > 0) return [value, value, value];
  if (Array.isArray(value) && value.length === 3) {
    const tuple = value.map((item) => Number(item));
    if (tuple.every((item) => Number.isFinite(item) && item > 0)) return [tuple[0], tuple[1], tuple[2]];
  }
  throw new SceneBakeError("props/param-invalid", `参数 ${key} 必须是正数或三元正数组`, { key, value });
}

/** 材质 id：缺省 m_default，空串/非字符串拒绝。 */
export function readMaterialId(params: Readonly<Record<string, unknown>>): string {
  const value = params["material"];
  if (value === undefined) return "m_default";
  if (typeof value !== "string" || value.length === 0) {
    throw new SceneBakeError("props/param-invalid", "参数 material 必须是非空字符串", { value });
  }
  return value;
}

/** 圆角：默认 2 cm（机加工道具的常见棱边），薄板按最薄边 45% 自动收敛；显式超限直接拒绝。 */
export function readBevel(params: Readonly<Record<string, unknown>>, size: readonly [number, number, number]): number {
  const limit = Math.min(size[0], size[1], size[2]) * 0.45;
  const value = params["bevel"];
  if (value === undefined) return Math.min(0.02, limit);
  if (typeof value !== "number" || !Number.isFinite(value) || value < 0) {
    throw new SceneBakeError("props/param-invalid", `参数 bevel 必须是非负数字，实际: ${String(value)}`, { value });
  }
  if (value > limit) {
    throw new SceneBakeError(
      "props/param-invalid",
      `参数 bevel=${value} 超过最薄边允许的 ${limit.toFixed(4)}（圆角不能吃掉形体）`,
      { bevel: value, limit },
    );
  }
  return value;
}

/** 主面外凸：默认关闭（低密度网格上外凸会放大「每三角一档」的色阶），显式 0 关闭。 */
export function readBulge(params: Readonly<Record<string, unknown>>, size: readonly [number, number, number]): number {
  const value = params["bulge"];
  if (value === undefined) return 0; // 默认关闭：低密度网格上外凸会放大「每三角一档」的色阶
  if (typeof value !== "number" || !Number.isFinite(value) || value < 0) {
    throw new SceneBakeError("props/param-invalid", `参数 bulge 必须是非负数字，实际: ${String(value)}`, { value });
  }
  return value;
}

/**
 * `ripple`：沿法线的正弦位移。写成对象是为了三个量各自可调——幅度管褶深、周期数管褶
 * 的条数（沿 U 一圈）、相位用来让同一参数的多件错开（否则并排的两片布褶完全同步，
 * 一眼假）。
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
 * 圆角弧度细分：默认 2（三角数 = 12 + 16s + 16s²，s=2 为 108）。
 *
 * 这里曾经默认 4，但旧的"伪圆角"（3×3×3 盒顶点内缩）恒为 96 顶点 / 108 三角，segments
 * 完全不参与，4 只是个空转的默认值。换成真 Minkowski 内核后 segments 真的按 s 切弧，
 * 默认 2 才能保持原库的面数不涨（s=4 会到 332 三角/盒，40 尺柜直接从 10.4k 涨到 31.9k）。
 */
export function readSegments(params: Readonly<Record<string, unknown>>): number {
  const value = params["bevelSegments"];
  if (value === undefined) return 2;
  if (typeof value !== "number" || !Number.isFinite(value)) {
    throw new SceneBakeError("props/param-invalid", `参数 bevelSegments 必须是数字，实际: ${String(value)}`, { value });
  }
  const rounded = Math.round(value);
  if (rounded < 1 || rounded > 8) {
    throw new SceneBakeError("props/param-invalid", `参数 bevelSegments=${value} 超出 1–8`, { value });
  }
  return rounded;
}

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

/** 任意一点（允许 0 与负值，因为局部原点常在件内部）。 */
export function readPoint(
  params: Readonly<Record<string, unknown>>,
  key: string,
  fallback: [number, number, number],
): [number, number, number] {
  const value = params[key];
  if (value === undefined) return fallback;
  if (!Array.isArray(value) || value.length !== 3) {
    throw new SceneBakeError("props/param-invalid", `参数 ${key} 必须是 [x,y,z]`, { key, value });
  }
  const tuple = value.map((item) => Number(item));
  if (!tuple.every((item) => Number.isFinite(item))) {
    throw new SceneBakeError("props/param-invalid", `参数 ${key} 的分量必须是有限数字`, { key, value });
  }
  return [tuple[0], tuple[1], tuple[2]] as [number, number, number];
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
  const value = params["outline"];
  if (!Array.isArray(value) || value.length < 3) {
    throw new SceneBakeError("props/param-invalid", "参数 outline 必须是至少 3 个 [x,y] 的数组", { value });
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

/** lathe 参数表 → `LatheOptions`（内容 builder 与几何工厂注入共用）。 */
export function latheOptions(
  params: Readonly<Record<string, unknown>>,
): LatheOptions & { refine: number; pleats?: PanelPleatsOptions } {
  const stationBudget = params["stationBudget"];
  if (stationBudget !== undefined && (typeof stationBudget !== "number" || !Number.isFinite(stationBudget) || stationBudget < 2)) {
    throw new SceneBakeError(
      "props/param-invalid",
      `参数 stationBudget 必须是 ≥2 的数字，实际: ${String(stationBudget)}`,
      { value: stationBudget },
    );
  }
  return {
    profile: readProfile(params),
    segments: Math.round(readNumber(params, "segments", 28, 3, 128)),
    refine: Math.round(readNumber(params, "refine", 2, 1, 6)),
    arcStartDeg: readNumber(params, "arcStartDeg", 0, -360, 360),
    arcLengthDeg: readNumber(params, "arcLengthDeg", 360, 5, 360),
    arcStartEndDeg: readNumber(params, "arcStartEndDeg", readNumber(params, "arcStartDeg", 0, -360, 360), -360, 360),
    arcLengthEndDeg: readNumber(params, "arcLengthEndDeg", readNumber(params, "arcLengthDeg", 360, 5, 360), 5, 360),
    adaptive: params["adaptive"] === true,
    ...(typeof stationBudget === "number" ? { stationBudget: Math.round(stationBudget) } : {}),
    pleats: readPleats(params),
  };
}

/**
 * sweep 参数表 → `SweepOptions`。
 *
 * 表面对处理（ripple/thickness/plates）不在这里：它属于装配期的表面后处理，
 * 由内容层 builder 追加；几何工厂只负责脊线扫掠本体。
 */
export function sweepOptions(
  params: Readonly<Record<string, unknown>>,
): SweepOptions & { refine: number; sides: number; capStart: boolean; capEnd: boolean } {
  const spine = readSpine(params);
  return {
    refine: Math.round(readNumber(params, "refine", 2, 1, 6)),
    spine,
    radii: readSweepRadii(params, spine.length),
    sides: Math.round(readNumber(params, "sides", 16, 3, 64)),
    capStart: params["capStart"] !== false,
    capEnd: params["capEnd"] !== false,
    widthAxis: readWidthAxis(params),
    clampToSpine: params["clampToSpine"] === true,
    adaptive: params["adaptive"] === true,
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

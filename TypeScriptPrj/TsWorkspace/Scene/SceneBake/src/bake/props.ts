/**
 * 内置通用 Props：只提供「框架级」几何原语（箱、墙、板、柱、管），
 * 目的是让管线可跑通并可被验证，而不是内容库。
 *
 * 纪律：
 * - 几何按 (kind, 参数) 缓存复用，批末统一释放；不允许每次 build 新建几何（批量会爆内存）。
 * - 未知参数不兜底：类型不符/越界直接抛，错误码稳定。
 * - 实例矩阵来自 object.matrix（ScenePlan 已反解），Props 不读声明、不重算坐标。
 */

import * as THREE from "three";
import type { ScenePlanObject } from "scene-framework";
import { type BuildContext, type PropBuilder, PropRegistry } from "scene-framework-three";
import { SceneBakeError } from "../errors.js";
import { contentHash } from "../hash.js";
import type { PlateOptions, RippleOptions } from "./surface.js";
import type { SweepWidthAxis } from "./geometry.js";
import {
  bakeBox,
  bakeEllipsoid,
  bakeLathe,
  bakeRoundedCylinder,
  bakeSkullCap,
  bakeSweep,
} from "./adapter.js";
import { domeShellProfile } from "./cap.js";

export interface PropParamSchema {
  readonly kind: string;
  readonly params: readonly { name: string; type: string; default: string; note: string }[];
}

function readNumber(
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

function readSize(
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

function readMaterialId(params: Readonly<Record<string, unknown>>): string {
  const value = params["material"];
  if (value === undefined) return "m_default";
  if (typeof value !== "string" || value.length === 0) {
    throw new SceneBakeError("props/param-invalid", "参数 material 必须是非空字符串", { value });
  }
  return value;
}

/** 圆角：默认 2 cm（机加工道具的常见棱边），薄板按最薄边 45% 自动收敛；显式超限直接拒绝。 */
function readBevel(params: Readonly<Record<string, unknown>>, size: readonly [number, number, number]): number {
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

/** 圆角弧度细分：默认 4（三角数 ≈ 12 + 24s + 16s²）。 */
/** 主面外凸：默认取最薄边 5%%（面板被内容物撑起的量），显式 0 关闭。 */
function readBulge(params: Readonly<Record<string, unknown>>, size: readonly [number, number, number]): number {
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
function readRipple(params: Readonly<Record<string, unknown>>): RippleOptions | undefined {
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
function readWidthAxis(params: Readonly<Record<string, unknown>>): SweepWidthAxis | undefined {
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
function readPlates(params: Readonly<Record<string, unknown>>): PlateOptions | undefined {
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

function readSegments(params: Readonly<Record<string, unknown>>): number {
  const value = params["bevelSegments"];
  if (value === undefined) return 4;
  if (typeof value !== "number" || !Number.isFinite(value)) {
    throw new SceneBakeError("props/param-invalid", `参数 bevelSegments 必须是数字，实际: ${String(value)}`, { value });
  }
  const rounded = Math.round(value);
  if (rounded < 1 || rounded > 8) {
    throw new SceneBakeError("props/param-invalid", `参数 bevelSegments=${value} 超出 1–8`, { value });
  }
  return rounded;
}

interface BatchKey {
  readonly batchId: string;
  readonly paramsKey: string;
  readonly materialId: string;
}

/** 批次身份 = kind + 几何相关参数 + 材质；与实例顺序无关。 */
export function propBatchKey(kind: string, params: Readonly<Record<string, unknown>>): BatchKey {
  const geometryParams: Record<string, unknown> = {};
  for (const key of Object.keys(params)) {
    if (key === "material") continue;
    geometryParams[key] = params[key];
  }
  const paramsKey = contentHash({ kind, params: geometryParams }).slice(0, 12);
  const materialId = readMaterialId(params);
  return { paramsKey, materialId, batchId: `${kind}|${paramsKey}|${materialId}` };
}

class GeometryCache {
  private readonly map = new Map<string, THREE.BufferGeometry>();

  get(key: string, factory: () => THREE.BufferGeometry): THREE.BufferGeometry {
    const cached = this.map.get(key);
    if (cached) return cached;
    const geometry = factory();
    this.map.set(key, geometry);
    return geometry;
  }

  dispose(): void {
    for (const geometry of this.map.values()) geometry.dispose();
    this.map.clear();
  }
}

export interface BuiltinProps {
  readonly registry: PropRegistry;
  readonly kinds: readonly string[];
  readonly schemas: readonly PropParamSchema[];
  dispose(): void;
}

export function createBuiltinProps(): BuiltinProps {
  const cache = new GeometryCache();
  const registry = new PropRegistry();
  const kinds: string[] = [];
  const schemas: PropParamSchema[] = [];

  const add = (
    schema: PropParamSchema,
    build: (ctx: BuildContext, params: Readonly<Record<string, unknown>>, object: ScenePlanObject) => void,
  ): void => {
    kinds.push(schema.kind);
    schemas.push(schema);
    const builder: PropBuilder = { kind: schema.kind, build };
    registry.register(builder);
  };

  const emit = (
    ctx: BuildContext,
    kind: string,
    params: Readonly<Record<string, unknown>>,
    object: ScenePlanObject,
    geometryFor: (paramsKey: string) => THREE.BufferGeometry,
  ): void => {
    const key = propBatchKey(kind, params);
    const material = ctx.materials.require(key.materialId);
    const geometry = cache.get(`${kind}|${key.paramsKey}`, () => geometryFor(key.paramsKey));
    ctx.batches.ensure(key.batchId, { geometry, material, castShadow: true, receiveShadow: true });
    ctx.batches.add(key.batchId, object.matrix);
  };

  add(
    {
      kind: "crate",
      params: [
        { name: "size", type: "number | [x,y,z]", default: "1", note: "箱体尺寸（米）" },
        { name: "material", type: "string", default: "m_default", note: "材质 id" },
        { name: "bevel", type: "number", default: "0.02", note: "棱边圆角半径（米）；0 = 直角盒" },
        { name: "bevelSegments", type: "number", default: "4", note: "圆角弧度细分 1–8（越大越圆）" },
      ],
    },
    (ctx, params, object) => {
      const size = readSize(params, "size", [1, 1, 1]);
      emit(ctx, "crate", params, object, () => bakeBox("crate", { width: size[0], height: size[1], depth: size[2], radius: readBevel(params, size), segments: readSegments(params), bulge: readBulge(params, size) }));
    },
  );

  add(
    {
      kind: "wall",
      params: [
        { name: "size", type: "[width,height,thickness]", default: "[2,2,0.2]", note: "墙面尺寸" },
        { name: "material", type: "string", default: "m_default", note: "材质 id" },
        { name: "bevel", type: "number", default: "0.02", note: "棱边圆角半径（米）；0 = 直角盒" },
        { name: "bevelSegments", type: "number", default: "4", note: "圆角弧度细分 1–8（越大越圆）" },
      ],
    },
    (ctx, params, object) => {
      const size = readSize(params, "size", [2, 2, 0.2]);
      emit(ctx, "wall", params, object, () => bakeBox("wall", { width: size[0], height: size[1], depth: size[2], radius: readBevel(params, size), segments: readSegments(params), bulge: readBulge(params, size) }));
    },
  );

  add(
    {
      kind: "floor",
      params: [
        { name: "size", type: "[width,thickness,depth]", default: "[4,0.15,4]", note: "地板尺寸" },
        { name: "material", type: "string", default: "m_default", note: "材质 id" },
        { name: "bevel", type: "number", default: "0.02", note: "棱边圆角半径（米）；0 = 直角盒" },
        { name: "bevelSegments", type: "number", default: "4", note: "圆角弧度细分 1–8（越大越圆）" },
      ],
    },
    (ctx, params, object) => {
      const size = readSize(params, "size", [4, 0.15, 4]);
      emit(ctx, "floor", params, object, () => bakeBox("floor", { width: size[0], height: size[1], depth: size[2], radius: readBevel(params, size), segments: readSegments(params), bulge: readBulge(params, size) }));
    },
  );

  add(
    {
      kind: "pillar",
      params: [
        { name: "radius", type: "number", default: "0.25", note: "半径" },
        { name: "height", type: "number", default: "2.4", note: "高度" },
        { name: "segments", type: "number", default: "20", note: "圆周分段（影响三角数）" },
        { name: "fillet", type: "number", default: "0", note: "端部圆角半径（米）；0 = 直角切口" },
        { name: "material", type: "string", default: "m_default", note: "材质 id" },
      ],
    },
    (ctx, params, object) => {
      const radius = readNumber(params, "radius", 0.25, 0.001, 20);
      const height = readNumber(params, "height", 2.4, 0.001, 40);
      const segments = Math.round(readNumber(params, "segments", 20, 3, 64));
      const fillet = readNumber(params, "fillet", 0, 0, Math.min(radius, height / 2) * 0.9);
      emit(
        ctx,
        "pillar",
        params,
        object,
        () => bakeRoundedCylinder({ radius, height, segments, fillet }),
      );
    },
  );

  add(
    {
      kind: "pipe",
      params: [
        { name: "radius", type: "number", default: "0.12", note: "半径" },
        { name: "length", type: "number", default: "1.5", note: "长度" },
        { name: "segments", type: "number", default: "14", note: "圆周分段" },
        { name: "fillet", type: "number", default: "0", note: "端部圆角半径（米）" },
        { name: "material", type: "string", default: "m_default", note: "材质 id" },
      ],
    },
    (ctx, params, object) => {
      const radius = readNumber(params, "radius", 0.12, 0.001, 10);
      const length = readNumber(params, "length", 1.5, 0.001, 40);
      const segments = Math.round(readNumber(params, "segments", 14, 3, 64));
      const fillet = readNumber(params, "fillet", 0, 0, Math.min(radius, length / 2) * 0.9);
      emit(ctx, "pipe", params, object, () => {
        // 圆柱默认沿 +Y；旋转到 +Z，便于水平铺管。
        const cylinder = bakeRoundedCylinder({ radius, height: length, segments, fillet });
        cylinder.rotateX(Math.PI / 2);
        return cylinder;
      });
    },
  );

  registerSurfaceProps(add, emit);

  return { registry, kinds, schemas, dispose: () => cache.dispose() };
}

function readProfile(
  params: Readonly<Record<string, unknown>>,
): [number, number][] {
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

function readSpine(
  params: Readonly<Record<string, unknown>>,
): [number, number, number][] {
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
function readSweepRadii(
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

/** 注册通用曲面 kind（lathe / sweep / ellipsoid）：复用宿主 props 的缓存、批次与材质通道。 */
function registerSurfaceProps(
  add: (
    schema: PropParamSchema,
    build: (ctx: BuildContext, params: Readonly<Record<string, unknown>>, object: ScenePlanObject) => void,
  ) => void,
  emit: (
    ctx: BuildContext,
    kind: string,
    params: Readonly<Record<string, unknown>>,
    object: ScenePlanObject,
    geometryFor: (paramsKey: string) => THREE.BufferGeometry,
  ) => void,
): void {
  add(
    {
      kind: "lathe",
      params: [
        { name: "profile", type: "[radius,height][]", default: "必填", note: "剖面点序列，≥2 点；半径 ≥ 0" },
        { name: "segments", type: "number", default: "28", note: "圆周分段 3–128" },
        { name: "refine", type: "number", default: "2", note: "母线细分倍数 1–6（抹圆折角，曲面更连续）" },
        { name: "thickness", type: "number", default: "0", note: "壳厚（米）：>0 时生成有边缘厚度的闭合壳（需剖面开口）" },
        { name: "ripple", type: "{amplitude,cycles,phase}", default: "关", note: "沿法线的正弦位移：裙摆/瓦楞/褶皱" },
        { name: "plates", type: "{bands,thickness,gap,step}", default: "关", note: "分片甲：沿母线切 N 片、每片独立成壳（叠甲的读法）" },
        { name: "material", type: "string", default: "m_default", note: "材质 id" },
      ],
    },
    (ctx, params, object) => {
      const profile = readProfile(params);
      const segments = Math.round(readNumber(params, "segments", 28, 3, 128));
      emit(ctx, "lathe", params, object, () =>
        bakeLathe({
          profile,
          segments,
          refine: Math.round(readNumber(params, "refine", 2, 1, 6)),
          ripple: readRipple(params),
          thickness: readNumber(params, "thickness", 0, 0, 0.2),
          plates: readPlates(params),
        }),
      );
    },
  );

  add(
    {
      kind: "sweep",
      params: [
        { name: "spine", type: "[x,y,z][]", default: "必填", note: "脊线控制点，≥2 点（几何在局部坐标里直接成型）" },
        { name: "radii", type: "number | number[] | [rx,ry][]", default: "0.1", note: "截面半径，长度须等于脊线点数" },
        { name: "sides", type: "number", default: "16", note: "截面圆周分段 3–64" },
        { name: "refine", type: "number", default: "2", note: "脊线与半径细分倍数 1–6（抹圆折角）" },
        { name: "capStart/capEnd", type: "boolean", default: "true", note: "两端是否封口（做壳时要关掉）" },
        { name: "thickness", type: "number", default: "0", note: "壳厚（米）：>0 时生成有边缘厚度的闭合壳" },
        { name: "ripple", type: "{amplitude,cycles,phase}", default: "关", note: "沿法线的正弦位移：布褶/瓦楞" },
        { name: "plates", type: "{bands,thickness,gap,step}", default: "关", note: "分片甲：沿脊线切 N 片、每片独立成壳（叠甲的读法）" },
        { name: "widthAxis", type: "\"auto\"|\"x\"|\"y\"|\"z\"", default: "auto", note: "截面第二半径 radii[1] 的定向轴：显式声明后宽/厚不随脊线方向翻转" },
        { name: "clampToSpine", type: "boolean", default: "false", note: "端点截面压平到该站 Y：保证几何端点=脊线端点（薄片用，管道别开）" },
        { name: "material", type: "string", default: "m_default", note: "材质 id" },
      ],
    },
    (ctx, params, object) => {
      const spine = readSpine(params);
      const radii = readSweepRadii(params, spine.length);
      const sides = Math.round(readNumber(params, "sides", 16, 3, 64));
      emit(
        ctx,
        "sweep",
        params,
        object,
        () =>
          bakeSweep({
            refine: Math.round(readNumber(params, "refine", 2, 1, 6)),
            spine,
            radii,
            sides,
            capStart: params["capStart"] !== false,
            capEnd: params["capEnd"] !== false,
            ripple: readRipple(params),
            thickness: readNumber(params, "thickness", 0, 0, 0.2),
            plates: readPlates(params),
            widthAxis: readWidthAxis(params),
            clampToSpine: params["clampToSpine"] === true,
          }),
      );
    },
  );

  add(
    {
      kind: "ellipsoid",
      params: [
        { name: "size", type: "number | [rx,ry,rz]", default: "0.2", note: "三轴半径（米）" },
        { name: "segments", type: "number", default: "24", note: "经度分段 6–128" },
        { name: "rings", type: "number", default: "16", note: "纬度分段 3–128" },
        { name: "material", type: "string", default: "m_default", note: "材质 id" },
      ],
    },
    (ctx, params, object) => {
      const radii = readSize(params, "size", [0.2, 0.2, 0.2]);
      const segments = Math.round(readNumber(params, "segments", 24, 6, 128));
      const rings = Math.round(readNumber(params, "rings", 16, 3, 128));
      emit(ctx, "ellipsoid", params, object, () => bakeEllipsoid({
        radii: [radii[0] / 2, radii[1] / 2, radii[2] / 2],
        segments,
        rings,
      }));
    },
  );

  add(
    {
      kind: "skullCap",
      params: [
        { name: "radii", type: "[rx,ry,rz]", default: "[0.08,0.11,0.09]", note: "颅骨半轴（米）：不是直径，不要和 ellipsoid 的 size 混用" },
        { name: "front", type: "number", default: "62", note: "前额方向的极角（度）：越小越露额头" },
        { name: "back", type: "number", default: "132", note: "后脑方向的极角（度）：越大越披到颈后" },
        { name: "segments", type: "number", default: "32", note: "方位分段 8–128" },
        { name: "rings", type: "number", default: "14", note: "纵向分段 2–96" },
        { name: "thickness", type: "number", default: "0.012", note: "壳厚（米）：只加底口唇边" },
        { name: "ripple", type: "{amplitude,cycles,phase}", default: "关", note: "沿法线位移；cycles 在这里等于「一圈几道发绺」" },
        { name: "material", type: "string", default: "m_default", note: "材质 id" },
      ],
    },
    (ctx, params, object) => {
      const radii = readSize(params, "radii", [0.08, 0.11, 0.09]);
      const front = readNumber(params, "front", 62, 10, 170);
      const back = readNumber(params, "back", 132, 12, 178);
      const segments = Math.round(readNumber(params, "segments", 32, 8, 128));
      const rings = Math.round(readNumber(params, "rings", 14, 2, 96));
      emit(ctx, "skullCap", params, object, () =>
        bakeSkullCap({
          radii: [radii[0], radii[1], radii[2]],
          front,
          back,
          segments,
          rings,
          ripple: readRipple(params),
          thickness: readNumber(params, "thickness", 0.012, 0, 0.2),
        }),
      );
    },
  );

  add(
    {
      kind: "domeShell",
      params: [
        { name: "radius", type: "number", default: "0.12", note: "水平半径（米）" },
        { name: "height", type: "number", default: "0.10", note: "顶点高出边缘的高度（米）" },
        { name: "thetaMax", type: "number", default: "92", note: "弧终止极角（度）：90 边缘竖直，>90 内收" },
        { name: "flange", type: "number", default: "0.018", note: "底部向外翻的唇边宽度（米）" },
        { name: "lip", type: "number", default: "0.014", note: "唇边向下厚度（米）" },
        { name: "samples", type: "number", default: "14", note: "弧采样点数 4–48" },
        { name: "segments", type: "number", default: "48", note: "圆周分段 3–128" },
        { name: "refine", type: "number", default: "1", note: "母线细分 1–6" },
        { name: "thickness", type: "number", default: "0.012", note: "壳厚（米）" },
        { name: "plates", type: "{bands,thickness,gap,step}", default: "关", note: "分片甲" },
        { name: "material", type: "string", default: "m_default", note: "材质 id" },
      ],
    },
    (ctx, params, object) => {
      const radius = readNumber(params, "radius", 0.12, 0.005, 4);
      const height = readNumber(params, "height", 0.1, 0.005, 4);
      const thetaMax = readNumber(params, "thetaMax", 92, 30, 150);
      const flange = readNumber(params, "flange", 0.018, 0, 0.2);
      const lip = readNumber(params, "lip", 0.014, 0, 0.2);
      const samples = Math.round(readNumber(params, "samples", 14, 4, 48));
      const segments = Math.round(readNumber(params, "segments", 48, 3, 128));
      emit(ctx, "domeShell", params, object, () =>
        bakeLathe({
          profile: domeShellProfile({ radius, height, thetaMax, flange, lip, samples }),
          segments,
          refine: Math.round(readNumber(params, "refine", 1, 1, 6)),
          ripple: readRipple(params),
          thickness: readNumber(params, "thickness", 0.012, 0, 0.2),
          plates: readPlates(params),
        }),
      );
    },
  );
}

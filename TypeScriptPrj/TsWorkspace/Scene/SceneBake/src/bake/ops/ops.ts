/**
 * 通用算子栈 `ops`（P1-2 起）：与 kind 正交的尾键，所有行码（c/w/f/p/t/l/e/x/s/n/r/q/h/g/z）都接受。
 *
 * 声明形态（`ROW_EXTRA_SCHEMA` 之外的通用尾槽，Frame `rowSchema.ts::UNIVERSAL_EXTRA`）：
 *   { "ops": { "subdiv": { "levels": 1, "boundary": "edge", "crease": { "angle": 40 } } } }
 *   { "ops": { "sweep": { "path": [[0,0,0],…], "profile": "rect", "width": 0.12, "height": 0.1 } } }
 * 为什么是「按算子 id 键控的对象」而不是数组：§4.2 的算子栈顺序是**固定语义顺序**
 * （sweep(生成) → subdiv(CC) → bevel → cut → solidify → plates → mirror → normals → uv），
 * 不由声明顺序决定；对象键控天然无顺序歧义，也天然是「族内常量」（archetypeInfer 的 restOf 比较）。
 *
 * 本文件是 ops 的**唯一声明源**：缺省 / 取值范围 / 已知算子表都在这里；
 * 读入校验（readOps）同时被参数审计（paramAudit，计划期诊断）与几何层（applyOps）复用，不抄第二份。
 * Frame `archetypeRuntime.ts::subdivLevelsOf` 只读 `levels`（三角数公式用），缺省值必须与这里一致。
 *
 * 两类算子：
 *   - 生成式 `sweep`（P2-0c / G3）：以声明（截面 × 路径）**取代**输入几何，固定在链首；
 *     内核 = `bake/shape/extrude.ts::sweepProfileAlongPath`（与 P1-1 `x.path` 同一份 RMF 扫掠）。
 *     三角口径：R = 外环点数 + Σ 孔环点数；H = 孔环数；S = path 站数；total = 2(S−1)R + 2(R + 2H − 2)。
 *   - 后处理 `subdiv`（P1-2）：Catmull-Clark 细分，接在生成式算子之后。
 */

import type * as THREE from "three";
import { parseContourPoints, validateContour, type ContourPoint } from "scene-framework";
import { SceneBakeError } from "../../errors.js";
import { sweepProfileAlongPath } from "../shape/extrude.js";
import {
  SUBDIV_DEFAULT_BOUNDARY,
  SUBDIV_DEFAULT_LEVELS,
  SUBDIV_MAX_LEVELS,
  subdivideGeometry,
  type SubdivBoundary,
} from "../topology/subdiv.js";

export const OPS_PARAM = "ops";

/**
 * 已知算子 id（固定语义顺序）：`sweep`（生成式，链首：以声明取代输入几何）→ `subdiv`（后处理）。
 * 生成式算子固定排在链首，后处理算子按 §4.2 的语义顺序追加在 subdiv 之后（bevel / cut …）。
 */
export const OPS_IDS = ["sweep", "subdiv"] as const;
export type OpId = (typeof OPS_IDS)[number];

export interface SubdivOpDecl {
  levels?: number;
  boundary?: SubdivBoundary;
  crease?: { angle?: number; edges?: number[] };
}

/**
 * 生成式扫掠算子 `ops.sweep`（P2-0c / G3）：
 *   { path: [[x,y,z],…]（≥2 站）, profile: "rect" | [[x,y],…]（≥3 点）, width?, height?（rect 必填）,
 *     holes?: [[[x,y],…],…], scale?: [[t,s],…], twist?: [[t,度],…] }
 * 截面在每站的 RMF 标架（normal → u，binormal → v）上铺开；两端封盖。
 */
export interface SweepOpDecl {
  readonly path: readonly [number, number, number][];
  /** "rect" = 内置矩形截面（居中，需 width / height）；否则为显式外环点列。 */
  readonly profile: "rect" | readonly ContourPoint[];
  readonly width?: number;
  readonly height?: number;
  readonly holes?: readonly ContourPoint[][];
  readonly scale?: readonly [number, number][];
  readonly twist?: readonly [number, number][];
}

export interface RowOpsDecl {
  sweep?: SweepOpDecl;
  subdiv?: SubdivOpDecl;
}

const SUBDIV_KEYS: ReadonlySet<string> = new Set(["levels", "boundary", "crease"]);
const CREASE_KEYS: ReadonlySet<string> = new Set(["angle", "edges"]);
const SWEEP_KEYS: ReadonlySet<string> = new Set(["path", "profile", "width", "height", "holes", "scale", "twist"]);
/** 矩形截面边长上限（米，与 extrude.depth 同量级；只拦明显的单位错，不设几何约束）。 */
const SWEEP_MAX_SIDE = 400;

function isPlainObject(value: unknown): value is Record<string, unknown> {
  return typeof value === "object" && value !== null && !Array.isArray(value);
}

function fail(code: string, message: string, detail?: unknown): never {
  throw new SceneBakeError(code, message, detail);
}

function isFiniteNumber(value: unknown): value is number {
  return typeof value === "number" && Number.isFinite(value);
}

function readSubdiv(raw: unknown, where: string): SubdivOpDecl {
  if (!isPlainObject(raw)) fail("ops/param-invalid", `${where} 必须是对象 { levels, boundary, crease }`, { value: raw });
  for (const key of Object.keys(raw)) {
    if (!SUBDIV_KEYS.has(key)) fail("ops/param-invalid", `${where}: 不认识的键 "${key}"（可用 levels / boundary / crease）`, { key });
  }
  const out: SubdivOpDecl = { levels: SUBDIV_DEFAULT_LEVELS, boundary: SUBDIV_DEFAULT_BOUNDARY };
  if (raw["levels"] !== undefined && raw["levels"] !== null) {
    const levels = raw["levels"];
    if (typeof levels !== "number" || !Number.isInteger(levels) || levels < 1 || levels > SUBDIV_MAX_LEVELS) {
      fail("ops/param-invalid", `${where}.levels 必须是 1–${SUBDIV_MAX_LEVELS} 的整数`, { value: levels });
    }
    out.levels = levels;
  }
  if (raw["boundary"] !== undefined && raw["boundary"] !== null) {
    const boundary = raw["boundary"];
    if (boundary !== "edge" && boundary !== "corner") {
      fail("ops/param-invalid", `${where}.boundary 只能是 "edge" / "corner"`, { value: boundary });
    }
    out.boundary = boundary;
  }
  if (raw["crease"] !== undefined && raw["crease"] !== null) {
    const creaseRaw = raw["crease"];
    if (!isPlainObject(creaseRaw)) fail("ops/param-invalid", `${where}.crease 必须是对象 { angle?, edges? }`, { value: creaseRaw });
    for (const key of Object.keys(creaseRaw)) {
      if (!CREASE_KEYS.has(key)) fail("ops/param-invalid", `${where}.crease: 不认识的键 "${key}"（可用 angle / edges）`, { key });
    }
    const crease: { angle?: number; edges?: number[] } = {};
    if (creaseRaw["angle"] !== undefined && creaseRaw["angle"] !== null) {
      const angle = creaseRaw["angle"];
      if (typeof angle !== "number" || !Number.isFinite(angle) || angle <= 0 || angle > 180) {
        fail("ops/param-invalid", `${where}.crease.angle 必须是 (0, 180] 的角度（度）`, { value: angle });
      }
      crease.angle = angle;
    }
    if (creaseRaw["edges"] !== undefined && creaseRaw["edges"] !== null) {
      const edges = creaseRaw["edges"];
      if (!Array.isArray(edges) || !edges.every((item) => typeof item === "number" && Number.isInteger(item) && item >= 0)) {
        fail("ops/param-invalid", `${where}.crease.edges 必须是边下标（非负整数）数组`, { value: edges });
      }
      crease.edges = [...(edges as number[])];
    }
    out.crease = crease;
  }
  return out;
}

function readSweepPath(value: unknown, where: string): [number, number, number][] {
  if (!Array.isArray(value) || value.length < 2) {
    fail("ops/param-invalid", `${where} 至少需要 2 个 [x,y,z] 站点`, { value });
  }
  return value.map((item, index) => {
    if (!Array.isArray(item) || item.length !== 3 || !item.every(isFiniteNumber)) {
      fail("ops/param-invalid", `${where}[${index}] 必须是 [x,y,z] 有限数字`, { value: item });
    }
    return [item[0] as number, item[1] as number, item[2] as number];
  });
}

function readSweepRing(value: unknown, where: string): ContourPoint[] {
  const points = parseContourPoints(value);
  if (!points || points.length < 3 || !points.every((p) => isFiniteNumber(p[0]) && isFiniteNumber(p[1]))) {
    fail("ops/param-invalid", `${where} 必须是至少 3 个 [x,y] 数字对的闭合环`, { value });
  }
  return points.map((p) => [p[0], p[1]] as ContourPoint);
}

function readSweepSide(value: unknown, where: string): number {
  if (!isFiniteNumber(value) || value <= 0 || value > SWEEP_MAX_SIDE) {
    fail("ops/param-invalid", `${where} 必须是 (0, ${SWEEP_MAX_SIDE}] 的数字`, { value });
  }
  return value;
}

function readSweepTable(value: unknown, where: string): [number, number][] | undefined {
  if (value === undefined || value === null) return undefined;
  if (!Array.isArray(value) || value.length === 0) {
    fail("ops/param-invalid", `${where} 必须是 [[t, 数值], …] 表`, { value });
  }
  const out: [number, number][] = [];
  for (const [index, item] of value.entries()) {
    if (!Array.isArray(item) || item.length !== 2 || !isFiniteNumber(item[0]) || !isFiniteNumber(item[1])) {
      fail("ops/param-invalid", `${where}[${index}] 必须是 [t, 数值]`, { value: item });
    }
    const prev = out[out.length - 1];
    if (prev && item[0] < prev[0]) {
      fail("ops/param-invalid", `${where} 的 t 必须非降序`, { value });
    }
    out.push([item[0], item[1]]);
  }
  return out;
}

/** 内置矩形截面（居中，CCW）：宽 width 沿 u（normal）、高 height 沿 v（binormal）。 */
function rectSweepOutline(width: number, height: number): ContourPoint[] {
  const hw = width / 2;
  const hh = height / 2;
  return [[-hw, -hh], [hw, -hh], [hw, hh], [-hw, hh]];
}

function sweepOutlineOf(op: SweepOpDecl): ContourPoint[] {
  return op.profile === "rect" ? rectSweepOutline(op.width as number, op.height as number) : [...op.profile];
}

function readSweep(raw: unknown, where: string): SweepOpDecl {
  if (!isPlainObject(raw)) {
    fail("ops/param-invalid", `${where} 必须是对象 { path, profile, width?, height?, holes?, scale?, twist? }`, { value: raw });
  }
  for (const key of Object.keys(raw)) {
    if (!SWEEP_KEYS.has(key)) {
      fail("ops/param-invalid", `${where}: 不认识的键 "${key}"（可用 path / profile / width / height / holes / scale / twist）`, { key });
    }
  }
  if (raw["path"] === undefined || raw["path"] === null) {
    fail("ops/param-invalid", `${where}.path 必填：[x,y,z] 站点数组（≥2 站）`);
  }
  const path = readSweepPath(raw["path"], `${where}.path`);

  const profileRaw = raw["profile"];
  const hasWidth = raw["width"] !== undefined && raw["width"] !== null;
  const hasHeight = raw["height"] !== undefined && raw["height"] !== null;
  let profile: "rect" | ContourPoint[];
  let width: number | undefined;
  let height: number | undefined;
  if (profileRaw === "rect") {
    if (!hasWidth) fail("ops/param-invalid", `${where}.width 在 profile="rect" 时必填（矩形宽，沿 u 轴）`);
    if (!hasHeight) fail("ops/param-invalid", `${where}.height 在 profile="rect" 时必填（矩形高，沿 v 轴）`);
    width = readSweepSide(raw["width"], `${where}.width`);
    height = readSweepSide(raw["height"], `${where}.height`);
    profile = "rect";
  } else if (Array.isArray(profileRaw)) {
    if (hasWidth || hasHeight) {
      fail("ops/param-invalid", `${where}: profile 为 [[x,y],…] 点列时不接受 width / height`);
    }
    profile = readSweepRing(profileRaw, `${where}.profile`);
  } else {
    fail("ops/param-invalid", `${where}.profile 必须是 "rect" 或至少 3 个 [x,y] 的点列`, { value: profileRaw });
  }

  let holes: ContourPoint[][] | undefined;
  if (raw["holes"] !== undefined && raw["holes"] !== null) {
    if (!Array.isArray(raw["holes"])) fail("ops/param-invalid", `${where}.holes 必须是孔环点列表的数组`, { value: raw["holes"] });
    const rings = raw["holes"].map((ring, index) => readSweepRing(ring, `${where}.holes[${index}]`));
    if (rings.length > 0) holes = rings;
  }

  const scale = readSweepTable(raw["scale"], `${where}.scale`);
  const twist = readSweepTable(raw["twist"], `${where}.twist`);

  // 截面合法性（自交 / 孔越界 / 孔相交）在读取期就校验，计划期诊断与几何首次成型同一个报错点。
  const outline = profile === "rect" ? rectSweepOutline(width as number, height as number) : profile;
  const contour = { outer: { points: outline }, holes: (holes ?? []).map((points) => ({ points })) };
  const issues = validateContour(contour).filter((issue) => issue.severity === "error");
  if (issues.length > 0) {
    fail("ops/param-invalid", `${where}: ${issues[0]!.message}`, { issues });
  }

  return {
    path,
    profile,
    ...(width !== undefined ? { width } : {}),
    ...(height !== undefined ? { height } : {}),
    ...(holes ? { holes } : {}),
    ...(scale ? { scale } : {}),
    ...(twist ? { twist } : {}),
  };
}

/** 解析并校验 `params.ops`；未声明返回 undefined。非法一律显式抛 `ops/*` 错误码。 */
export function readOps(params: Readonly<Record<string, unknown>>, where = `params.${OPS_PARAM}`): RowOpsDecl | undefined {
  const raw = params[OPS_PARAM];
  if (raw === undefined || raw === null) return undefined;
  if (!isPlainObject(raw)) {
    fail("ops/param-invalid", `${where} 必须是对象 { sweep?: { path, profile, … }, subdiv?: { levels, boundary, crease } }`, { value: raw });
  }
  for (const key of Object.keys(raw)) {
    if (!(OPS_IDS as readonly string[]).includes(key)) {
      fail("ops/unknown-op", `${where}: 不认识的算子 "${key}"；可用 ${OPS_IDS.join(" / ")}`, { op: key });
    }
  }
  const ops: RowOpsDecl = {};
  if (raw["sweep"] !== undefined && raw["sweep"] !== null) ops.sweep = readSweep(raw["sweep"], `${where}.sweep`);
  if (raw["subdiv"] !== undefined && raw["subdiv"] !== null) ops.subdiv = readSubdiv(raw["subdiv"], `${where}.subdiv`);
  return Object.keys(ops).length > 0 ? ops : undefined;
}

/** 已声明的 subdiv 级数（0 = 未开）。Frame triOf 的同名口径以本函数为准。 */
export function subdivLevelsOf(ops: RowOpsDecl | undefined): number {
  return ops?.subdiv ? (ops.subdiv.levels ?? SUBDIV_DEFAULT_LEVELS) : 0;
}

/**
 * 对**已解析**的 ops 声明施加固定后处理链（readOps 的结果直接复用，不重复校验）。
 * solidSet 零件级 ops 走这里：读一次、applyOpsDecl 一次，与节点级同一真源。
 */
export function applyOpsDecl(
  geometry: THREE.BufferGeometry,
  ops: RowOpsDecl | undefined,
): THREE.BufferGeometry {
  if (!ops) return geometry;
  let out = geometry;
  // 固定语义顺序：sweep（生成式：以声明取代输入几何）→ subdiv（后处理）→（bevel / cut 等追加在后）。
  if (ops.sweep) {
    out = sweepProfileAlongPath({
      outline: sweepOutlineOf(ops.sweep),
      holes: ops.sweep.holes,
      path: ops.sweep.path,
      scale: ops.sweep.scale,
      twist: ops.sweep.twist,
      label: "ops.sweep",
    });
  }
  if (ops.subdiv) {
    out = subdivideGeometry(out, {
      levels: ops.subdiv.levels,
      boundary: ops.subdiv.boundary,
      ...(ops.subdiv.crease ? { crease: ops.subdiv.crease } : {}),
    });
  }
  return out;
}

/**
 * 在固定后处理链之后施加 `ops`（由内容层发射器在几何建成、镜像之前调用）。
 * 未声明 ops 时原样返回（不 clone、不改引用）。
 */
export function applyOps(
  geometry: THREE.BufferGeometry,
  params: Readonly<Record<string, unknown>>,
  where = `params.${OPS_PARAM}`,
): THREE.BufferGeometry {
  return applyOpsDecl(geometry, readOps(params, where));
}
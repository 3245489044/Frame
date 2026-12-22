/**
 * 通用算子栈 `ops`（P1-2 起）：与 kind 正交的尾键，所有行码（c/w/f/p/t/l/e/x/s/n/r/q/h/g/z）都接受。
 *
 * 声明形态（`ROW_EXTRA_SCHEMA` 之外的通用尾槽，Frame `rowSchema.ts::UNIVERSAL_EXTRA`）：
 *   { "ops": { "subdiv": { "levels": 1, "boundary": "edge", "crease": { "angle": 40 } } } }
 *   { "ops": { "sweep": { "path": [[0,0,0],…], "profile": "rect", "width": 0.12, "height": 0.1 } } }
 * 为什么是「按算子 id 键控的对象」而不是数组：§4.2 的算子栈顺序是**固定语义顺序**
 * （generate(sweep) → subdivide → bevel → cut → deform → conform → displace → solidify
 *  → plates → mirror → normals → uv），不由声明顺序决定；对象键控天然没有顺序歧义，
 * 也天然是「族内常量」（archetypeInfer 的 restOf 比较）。
 *
 * 契约真源（B0-1）：算子清单 / 语义顺序 / 参数缺省 / 三角数规则在 Frame
 * `ir/contract/opsContracts.ts` 的 `OPS_CONTRACTS`。本文件只做「校验 + 几何实现」：
 *   - `OPS_IDS` 由 `OPS_CONTRACTS` 派生（不手写清单）；
 *   - `readOps` 按契约表逐算子分发 reader（读入校验 / 参数审计 paramAudit / 几何层 applyOps 共用同一份）；
 *   - `applyOpsDecl` 按契约表序调用实现表 `OP_IMPLS`。
 * 新增算子 = Frame 契约表追加一项 + 本文件 `OP_IMPLS` 登记一项（read + apply），不再改 triOf / infer / decodePart。
 *
 * 两类算子：
 *   - 生成式 `sweep`（P2-0c / G3）：以声明（截面 × 路径）**取代**输入几何，固定在链首；
 *     内核 = `bake/shape/extrude.ts::sweepProfileAlongPath`（与 P1-1 `x.path` 同一份 RMF 扫掠）。
 *     三角口径：R = 外环点数 + Σ 孔环点数；H = 孔环数；S = path 站数；total = 2(S−1)R + 2(R + 2H − 2)。
 *   - 后处理 `subdiv`（P1-2）：Catmull-Clark 细分，接在生成式算子之后。
 */

import type * as THREE from "three";
import {
  BEVEL_DEFAULT_ANGLE,
  BEVEL_DEFAULT_CLAMP_OVERLAP,
  BEVEL_DEFAULT_SEGMENTS,
  BEVEL_MAX_SEGMENTS,
  CUT_DEFAULT_CAP,
  CUT_DEFAULT_KEEP,
  OPS_CONTRACTS,
  opParamDefault,
  parseContourPoints,
  NORMALS_DEFAULT_AUTO_SMOOTH,
  NORMALS_DEFAULT_KEEP_SHARP,
  NORMALS_DEFAULT_THRESHOLD,
  NORMALS_DEFAULT_WEIGHT,
  SUBDIV_DEFAULT_BOUNDARY,
  SUBDIV_DEFAULT_CAGE,
  SUBDIV_DEFAULT_LEVELS,
  SUBDIV_MAX_LEVELS,
  validateContour,
  type ContourPoint,
} from "scene-framework";
import { SceneBakeError } from "../../errors.js";
import { sweepProfileAlongPath } from "../shape/extrude.js";
import { subdivideGeometry, type SubdivBoundary, type SubdivCage } from "../topology/subdiv.js";
import { applyBevel } from "./bevel.js";
import { applyConform, type ConformAxis, type ConformMode, type ConformTarget } from "./conform.js";
import { applyCut, type CutKeep } from "./cut.js";
import { applyDeform, type DeformAxis } from "./deform.js";
import { applyDisplaceOp } from "./displace.js";
import { applyNormals, type NormalsMode } from "./normals.js";

export const OPS_PARAM = "ops";

/** 已知算子 id（固定语义顺序，由契约表 `OPS_CONTRACTS` 派生）。 */
export const OPS_IDS: readonly string[] = OPS_CONTRACTS.map((contract) => contract.id);
export type OpId = string;

export interface SubdivOpDecl {
  levels?: number;
  boundary?: SubdivBoundary;
  cage?: SubdivCage;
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
  readonly pathResample?: "none" | "smooth";
}

/**
 * 着色算子 `ops.normals`（B0-3）：Auto Smooth + Weighted Normal。
 *   { autoSmooth: false | (0,180]（度，缺省 30）, weighted: boolean（缺省 true） }
 * 三角数不变；缺省值来自契约表 `OPS_CONTRACTS` 的 `normals.params`。
 */
export interface NormalsOpDecl {
  readonly autoSmooth: number | false;
  readonly weighted: boolean;
  readonly mode?: NormalsMode;
  readonly weight?: number;
  readonly threshold?: number;
  readonly keepSharp?: boolean;
}

/** ops.bevel（B1-1）：`{ width, segments, angle, clampOverlap }`（缺省取契约表常量）。 */
export interface BevelOpDecl {
  readonly width: number;
  readonly segments: number;
  readonly angle: number;
  readonly clampOverlap: boolean;
}

/** ops.cut（B1-2）：`{ plane: { point, normal }, keep, cap }`；normal 读入时归一化。 */
export interface CutOpDecl {
  readonly plane: { readonly point: [number, number, number]; readonly normal: [number, number, number] };
  readonly keep: CutKeep;
  readonly cap: boolean;
}

/** ops.deform（B1-3）：`{ bend?: { angle, axis, toward? }, twist?: { angle, axis } }`。 */
export interface DeformOpDecl {
  readonly bend?: { readonly angle: number; readonly axis: DeformAxis; readonly toward?: DeformAxis };
  readonly twist?: { readonly angle: number; readonly axis: DeformAxis };
}

/** ops.conform（B1-4）：`{ target, offset, mode }`。 */
export interface ConformOpDecl {
  readonly target: ConformTarget;
  readonly offset: number;
  readonly mode: ConformMode;
}

/** ops.displace（B1-5）：`{ ripple?, noise? }`；phase / seed 读入即填缺省（0）。 */
export interface DisplaceOpDecl {
  readonly ripple?: { readonly amplitude: number; readonly cycles: number; readonly phase: number };
  readonly noise?: { readonly amplitude: number; readonly freq: number; readonly octaves: number; readonly seed: number };
}

export interface RowOpsDecl {
  sweep?: SweepOpDecl;
  subdiv?: SubdivOpDecl;
  bevel?: BevelOpDecl;
  cut?: CutOpDecl;
  deform?: DeformOpDecl;
  conform?: ConformOpDecl;
  displace?: DisplaceOpDecl;
  normals?: NormalsOpDecl;
}

const SUBDIV_KEYS: ReadonlySet<string> = new Set(["levels", "boundary", "cage", "crease"]);
const CREASE_KEYS: ReadonlySet<string> = new Set(["angle", "edges"]);
const NORMALS_KEYS: ReadonlySet<string> = new Set(["autoSmooth", "weighted", "mode", "weight", "threshold", "keepSharp"]);
const SWEEP_KEYS: ReadonlySet<string> = new Set(["path", "profile", "width", "height", "holes", "scale", "twist", "pathResample"]);
const BEVEL_KEYS: ReadonlySet<string> = new Set(["width", "segments", "angle", "clampOverlap"]);
const CUT_KEYS: ReadonlySet<string> = new Set(["plane", "keep", "cap"]);
const DEFORM_KEYS: ReadonlySet<string> = new Set(["bend", "twist"]);
const CONFORM_KEYS: ReadonlySet<string> = new Set(["target", "offset", "mode"]);
const DISPLACE_KEYS: ReadonlySet<string> = new Set(["ripple", "noise"]);
const AXIS_VALUES: readonly string[] = ["x", "y", "z"];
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
  const out: SubdivOpDecl = { levels: SUBDIV_DEFAULT_LEVELS, boundary: SUBDIV_DEFAULT_BOUNDARY, cage: SUBDIV_DEFAULT_CAGE };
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
  if (raw["cage"] !== undefined && raw["cage"] !== null) {
    const cage = raw["cage"];
    if (cage !== "triangle" && cage !== "polygon") {
      fail("ops/param-invalid", `${where}.cage 只能是 "triangle" / "polygon"`, { value: cage });
    }
    out.cage = cage;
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

function readNormals(raw: unknown, where: string): NormalsOpDecl {
  if (!isPlainObject(raw)) fail("ops/param-invalid", `${where} 必须是对象 { autoSmooth, weighted }`, { value: raw });
  for (const key of Object.keys(raw)) {
    if (!NORMALS_KEYS.has(key)) fail("ops/param-invalid", `${where}: 不认识的键 "${key}"（可用 autoSmooth / weighted）`, { key });
  }
  let autoSmooth: number | false = NORMALS_DEFAULT_AUTO_SMOOTH;
  if (raw["autoSmooth"] !== undefined && raw["autoSmooth"] !== null) {
    const value = raw["autoSmooth"];
    if (value !== false) {
      if (typeof value !== "number" || !Number.isFinite(value) || value <= 0 || value > 180) {
        fail("ops/param-invalid", `${where}.autoSmooth 必须是 false 或 (0, 180] 的角度（度）`, { value });
      }
      autoSmooth = value;
    } else {
      autoSmooth = false;
    }
  }
  let weighted = true;
  if (raw["weighted"] !== undefined && raw["weighted"] !== null) {
    const value = raw["weighted"];
    if (typeof value !== "boolean") fail("ops/param-invalid", `${where}.weighted 必须是布尔`, { value });
    weighted = value;
  }
  let mode: NormalsMode | undefined;
  let weight: number | undefined;
  let threshold: number | undefined;
  let keepSharp: boolean | undefined;
  if (raw["mode"] !== undefined && raw["mode"] !== null) {
    const value = raw["mode"];
    if (value !== "area" && value !== "angle" && value !== "areaAngle" && value !== "uniform") {
      fail("ops/param-invalid", `${where}.mode 只能是 area / angle / areaAngle / uniform`, { value });
    }
    mode = value;
  }
  if (raw["weight"] !== undefined && raw["weight"] !== null) {
    const value = raw["weight"];
    if (typeof value !== "number" || !Number.isFinite(value) || value < 0 || value > 100) {
      fail("ops/param-invalid", `${where}.weight 必须在 [0, 100]`, { value });
    }
    weight = value;
  }
  if (raw["threshold"] !== undefined && raw["threshold"] !== null) {
    const value = raw["threshold"];
    if (typeof value !== "number" || !Number.isFinite(value) || value < 0 || value > 1) {
      fail("ops/param-invalid", `${where}.threshold 必须在 [0, 1]`, { value });
    }
    threshold = value;
  }
  if (raw["keepSharp"] !== undefined && raw["keepSharp"] !== null) {
    const value = raw["keepSharp"];
    if (typeof value !== "boolean") fail("ops/param-invalid", `${where}.keepSharp 必须是布尔`, { value });
    keepSharp = value;
  }
  return {
    autoSmooth,
    weighted,
    ...(mode === undefined ? {} : { mode }),
    ...(weight === undefined ? {} : { weight }),
    ...(threshold === undefined ? {} : { threshold }),
    ...(keepSharp === undefined ? {} : { keepSharp }),
  };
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
  let pathResample: "none" | "smooth" | undefined;
  if (raw["pathResample"] !== undefined && raw["pathResample"] !== null) {
    const value = raw["pathResample"];
    if (value !== "none" && value !== "smooth") {
      fail("ops/param-invalid", `${where}.pathResample 只能是 "none" | "smooth"`, { value });
    }
    if (value === "smooth") pathResample = "smooth";
  }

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
    ...(pathResample ? { pathResample } : {}),
  };
}

function checkKeys(raw: Record<string, unknown>, allowed: ReadonlySet<string>, where: string, hint: string): void {
  for (const key of Object.keys(raw)) {
    if (!allowed.has(key)) fail("ops/param-invalid", `${where}: 不认识的键 "${key}"（可用 ${hint}）`, { key });
  }
}

function readAxis(raw: unknown, where: string, fallback: DeformAxis): DeformAxis {
  if (raw === undefined || raw === null) return fallback;
  if (typeof raw !== "string" || !AXIS_VALUES.includes(raw)) {
    fail("ops/param-invalid", `${where} 必须是 "x" | "y" | "z"`, { value: raw });
  }
  return raw as DeformAxis;
}

function readVec3(raw: unknown, where: string): [number, number, number] {
  if (!Array.isArray(raw) || raw.length !== 3 || !raw.every(isFiniteNumber)) {
    fail("ops/param-invalid", `${where} 必须是长度 3 的有限数数组`, { value: raw });
  }
  return [raw[0] as number, raw[1] as number, raw[2] as number];
}

function readBevel(raw: unknown, where: string): BevelOpDecl {
  if (!isPlainObject(raw)) fail("ops/param-invalid", `${where} 必须是对象 { width, segments?, angle?, clampOverlap? }`, { value: raw });
  checkKeys(raw, BEVEL_KEYS, where, "width / segments / angle / clampOverlap");
  const width = raw["width"];
  if (!isFiniteNumber(width) || !(width > 0) || width > 10) {
    fail("ops/param-invalid", `${where}.width 必填，且是 (0, 10] 的有限数（米）`, { value: width });
  }
  let segments = BEVEL_DEFAULT_SEGMENTS;
  if (raw["segments"] !== undefined && raw["segments"] !== null) {
    const value = raw["segments"];
    if (typeof value !== "number" || !Number.isInteger(value) || value < 1 || value > BEVEL_MAX_SEGMENTS) {
      fail("ops/param-invalid", `${where}.segments 必须是 1..${BEVEL_MAX_SEGMENTS} 的整数`, { value });
    }
    segments = value;
  }
  let angle = BEVEL_DEFAULT_ANGLE;
  if (raw["angle"] !== undefined && raw["angle"] !== null) {
    const value = raw["angle"];
    if (!isFiniteNumber(value) || value <= 0 || value > 180) {
      fail("ops/param-invalid", `${where}.angle 必须是 (0, 180] 的角度（度）`, { value });
    }
    angle = value;
  }
  let clampOverlap = BEVEL_DEFAULT_CLAMP_OVERLAP;
  if (raw["clampOverlap"] !== undefined && raw["clampOverlap"] !== null) {
    const value = raw["clampOverlap"];
    if (typeof value !== "boolean") fail("ops/param-invalid", `${where}.clampOverlap 必须是布尔`, { value });
    clampOverlap = value;
  }
  return { width, segments, angle, clampOverlap };
}

function readCut(raw: unknown, where: string): CutOpDecl {
  if (!isPlainObject(raw)) fail("ops/param-invalid", `${where} 必须是对象 { plane, keep?, cap? }`, { value: raw });
  checkKeys(raw, CUT_KEYS, where, "plane / keep / cap");
  const planeRaw = raw["plane"];
  if (!isPlainObject(planeRaw)) fail("ops/param-invalid", `${where}.plane 必填：{ point, normal }`, { value: planeRaw });
  checkKeys(planeRaw, new Set(["point", "normal"]), `${where}.plane`, "point / normal");
  const point = readVec3(planeRaw["point"], `${where}.plane.point`);
  const normalRaw = readVec3(planeRaw["normal"], `${where}.plane.normal`);
  const nlen = Math.hypot(normalRaw[0], normalRaw[1], normalRaw[2]);
  if (!(nlen > 1e-12)) fail("ops/param-invalid", `${where}.plane.normal 不能为零向量`, { value: normalRaw });
  const normal: [number, number, number] = [normalRaw[0] / nlen, normalRaw[1] / nlen, normalRaw[2] / nlen];
  let keep: CutKeep = CUT_DEFAULT_KEEP;
  if (raw["keep"] !== undefined && raw["keep"] !== null) {
    const value = raw["keep"];
    if (value !== "positive" && value !== "negative" && value !== "both") {
      fail("ops/param-invalid", `${where}.keep 只能是 "positive" | "negative" | "both"`, { value });
    }
    keep = value;
  }
  let cap = CUT_DEFAULT_CAP;
  if (raw["cap"] !== undefined && raw["cap"] !== null) {
    const value = raw["cap"];
    if (typeof value !== "boolean") fail("ops/param-invalid", `${where}.cap 必须是布尔`, { value });
    cap = value;
  }
  return { plane: { point, normal }, keep, cap };
}

function readDeform(raw: unknown, where: string): DeformOpDecl {
  if (!isPlainObject(raw)) fail("ops/param-invalid", `${where} 必须是对象 { bend?, twist? }`, { value: raw });
  checkKeys(raw, DEFORM_KEYS, where, "bend / twist");
  const out: { bend?: DeformOpDecl["bend"]; twist?: DeformOpDecl["twist"] } = {};
  if (raw["bend"] !== undefined && raw["bend"] !== null) {
    const bendRaw = raw["bend"];
    if (!isPlainObject(bendRaw)) fail("ops/param-invalid", `${where}.bend 必须是对象 { angle, axis?, toward? }`, { value: bendRaw });
    checkKeys(bendRaw, new Set(["angle", "axis", "toward"]), `${where}.bend`, "angle / axis / toward");
    const angle = bendRaw["angle"];
    if (!isFiniteNumber(angle)) fail("ops/param-invalid", `${where}.bend.angle 必填，且是有限数（度）`, { value: angle });
    const axis = readAxis(bendRaw["axis"], `${where}.bend.axis`, "y");
    const towardRaw = bendRaw["toward"];
    let toward: DeformAxis | undefined;
    if (towardRaw !== undefined && towardRaw !== null) {
      toward = readAxis(towardRaw, `${where}.bend.toward`, "x");
      if (toward === axis) fail("ops/param-invalid", `${where}.bend.toward 不能与 bend.axis 相同`, { axis, toward });
    }
    out.bend = { angle, axis, ...(toward !== undefined ? { toward } : {}) };
  }
  if (raw["twist"] !== undefined && raw["twist"] !== null) {
    const twistRaw = raw["twist"];
    if (!isPlainObject(twistRaw)) fail("ops/param-invalid", `${where}.twist 必须是对象 { angle, axis? }`, { value: twistRaw });
    checkKeys(twistRaw, new Set(["angle", "axis"]), `${where}.twist`, "angle / axis");
    const angle = twistRaw["angle"];
    if (!isFiniteNumber(angle)) fail("ops/param-invalid", `${where}.twist.angle 必填，且是有限数（度）`, { value: angle });
    const axis = readAxis(twistRaw["axis"], `${where}.twist.axis`, "y");
    out.twist = { angle, axis };
  }
  if (!out.bend && !out.twist) fail("ops/param-invalid", `${where} 至少需要 bend 或 twist 之一`);
  return out;
}

function readConform(raw: unknown, where: string): ConformOpDecl {
  if (!isPlainObject(raw)) fail("ops/param-invalid", `${where} 必须是对象 { target, offset?, mode? }`, { value: raw });
  checkKeys(raw, CONFORM_KEYS, where, "target / offset / mode");
  const targetRaw = raw["target"];
  if (!isPlainObject(targetRaw)) fail("ops/param-invalid", `${where}.target 必填（对象：type = plane | cylinder | lathe）`, { value: targetRaw });
  const type = targetRaw["type"];
  let target: ConformTarget;
  if (type === "plane") {
    checkKeys(targetRaw, new Set(["type", "point", "normal"]), `${where}.target`, "type / point / normal");
    const point = readVec3(targetRaw["point"], `${where}.target.point`);
    const normal = readVec3(targetRaw["normal"], `${where}.target.normal`);
    if (!(Math.hypot(normal[0], normal[1], normal[2]) > 1e-12)) {
      fail("ops/param-invalid", `${where}.target.normal 不能为零向量`, { value: normal });
    }
    target = { type: "plane", point, normal };
  } else if (type === "cylinder") {
    checkKeys(targetRaw, new Set(["type", "center", "axis", "radius"]), `${where}.target`, "type / center? / axis? / radius");
    const radius = targetRaw["radius"];
    if (!isFiniteNumber(radius) || !(radius > 0)) fail("ops/param-invalid", `${where}.target.radius 必填，且是正有限数`, { value: radius });
    const center = targetRaw["center"] === undefined || targetRaw["center"] === null ? undefined : readVec3(targetRaw["center"], `${where}.target.center`);
    const axis = readAxis(targetRaw["axis"], `${where}.target.axis`, "y") as ConformAxis;
    target = { type: "cylinder", radius, axis, ...(center ? { center } : {}) };
  } else if (type === "lathe") {
    checkKeys(targetRaw, new Set(["type", "axis", "profile"]), `${where}.target`, "type / axis? / profile");
    const profileRaw = targetRaw["profile"];
    if (!Array.isArray(profileRaw) || profileRaw.length < 2) {
      fail("ops/param-invalid", `${where}.target.profile 至少需要 2 个 [r, t] 点`, { value: profileRaw });
    }
    const profile: [number, number][] = [];
    let prevT = -Infinity;
    for (const [index, item] of profileRaw.entries()) {
      if (!Array.isArray(item) || item.length !== 2 || !isFiniteNumber(item[0]) || !isFiniteNumber(item[1])) {
        fail("ops/param-invalid", `${where}.target.profile[${index}] 必须是 [r, t] 有限数`, { value: item });
      }
      const r = item[0] as number;
      const t = item[1] as number;
      if (!(r >= 0)) fail("ops/param-invalid", `${where}.target.profile[${index}] 半径必须 ≥ 0`, { value: item });
      if (!(t > prevT)) fail("ops/param-invalid", `${where}.target.profile 的 t 必须严格递增`, { index });
      prevT = t;
      profile.push([r, t]);
    }
    const axis = readAxis(targetRaw["axis"], `${where}.target.axis`, "y") as ConformAxis;
    target = { type: "lathe", axis, profile };
  } else {
    fail("ops/param-invalid", `${where}.target.type 必须是 "plane" | "cylinder" | "lathe"`, { value: type });
  }
  let offset = 0;
  if (raw["offset"] !== undefined && raw["offset"] !== null) {
    const value = raw["offset"];
    if (!isFiniteNumber(value) || value < 0 || value > 10) {
      fail("ops/param-invalid", `${where}.offset 必须是 [0, 10] 的有限数（米）`, { value });
    }
    offset = value;
  }
  let mode: ConformMode = "project";
  if (raw["mode"] !== undefined && raw["mode"] !== null) {
    const value = raw["mode"];
    if (value !== "project" && value !== "outward") fail("ops/param-invalid", `${where}.mode 只能是 "project" | "outward"`, { value });
    mode = value;
  }
  return { target, offset, mode };
}

function readDisplace(raw: unknown, where: string): DisplaceOpDecl {
  if (!isPlainObject(raw)) fail("ops/param-invalid", `${where} 必须是对象 { ripple?, noise? }`, { value: raw });
  checkKeys(raw, DISPLACE_KEYS, where, "ripple / noise");
  const out: { ripple?: DisplaceOpDecl["ripple"]; noise?: DisplaceOpDecl["noise"] } = {};
  if (raw["ripple"] !== undefined && raw["ripple"] !== null) {
    const rippleRaw = raw["ripple"];
    if (!isPlainObject(rippleRaw)) fail("ops/param-invalid", `${where}.ripple 必须是对象 { amplitude, cycles, phase? }`, { value: rippleRaw });
    checkKeys(rippleRaw, new Set(["amplitude", "cycles", "phase"]), `${where}.ripple`, "amplitude / cycles / phase");
    const amplitude = rippleRaw["amplitude"];
    if (!isFiniteNumber(amplitude) || !(amplitude > 0) || amplitude > 1) {
      fail("ops/param-invalid", `${where}.ripple.amplitude 必填，且是 (0, 1] 的有限数（米）`, { value: amplitude });
    }
    const cycles = rippleRaw["cycles"];
    if (typeof cycles !== "number" || !Number.isFinite(cycles) || cycles < 1 || cycles > 48) {
      fail("ops/param-invalid", `${where}.ripple.cycles 必填，且是 1..48 的数`, { value: cycles });
    }
    let phase = 0;
    if (rippleRaw["phase"] !== undefined && rippleRaw["phase"] !== null) {
      const value = rippleRaw["phase"];
      if (!isFiniteNumber(value) || value < 0 || value > 1) {
        fail("ops/param-invalid", `${where}.ripple.phase 必须是 [0, 1] 的有限数`, { value });
      }
      phase = value;
    }
    out.ripple = { amplitude, cycles, phase };
  }
  if (raw["noise"] !== undefined && raw["noise"] !== null) {
    const noiseRaw = raw["noise"];
    if (!isPlainObject(noiseRaw)) fail("ops/param-invalid", `${where}.noise 必须是对象 { amplitude, freq, octaves, seed? }`, { value: noiseRaw });
    checkKeys(noiseRaw, new Set(["amplitude", "freq", "octaves", "seed"]), `${where}.noise`, "amplitude / freq / octaves / seed");
    const amplitude = noiseRaw["amplitude"];
    if (!isFiniteNumber(amplitude) || !(amplitude > 0) || amplitude > 1) {
      fail("ops/param-invalid", `${where}.noise.amplitude 必填，且是 (0, 1] 的有限数（米）`, { value: amplitude });
    }
    const freq = noiseRaw["freq"];
    if (!isFiniteNumber(freq) || !(freq > 0) || freq > 64) {
      fail("ops/param-invalid", `${where}.noise.freq 必填，且是 (0, 64] 的有限数（周期/米）`, { value: freq });
    }
    const octaves = noiseRaw["octaves"];
    if (typeof octaves !== "number" || !Number.isInteger(octaves) || octaves < 1 || octaves > 3) {
      fail("ops/param-invalid", `${where}.noise.octaves 必填，且是 1..3 的整数`, { value: octaves });
    }
    let seed = 0;
    if (noiseRaw["seed"] !== undefined && noiseRaw["seed"] !== null) {
      const value = noiseRaw["seed"];
      if (typeof value !== "number" || !Number.isInteger(value) || Math.abs(value) > 2147483647) {
        fail("ops/param-invalid", `${where}.noise.seed 必须是 int32 整数`, { value });
      }
      seed = value;
    }
    out.noise = { amplitude, freq, octaves, seed };
  }
  if (!out.ripple && !out.noise) fail("ops/param-invalid", `${where} 至少需要 ripple 或 noise 之一`);
  return out;
}

/**
 * 算子实现表（契约表 `OPS_CONTRACTS` 的几何侧配对）：每个算子登记 `read`（校验 + 归一）与 `apply`（几何）。
 * `readOps` / `applyOpsDecl` 只按契约表遍历，不在这里写算子名单——新增算子 = 契约追加 + 本表登记。
 */
interface OpImpl {
  read(raw: unknown, where: string): unknown;
  apply(geometry: THREE.BufferGeometry, decl: unknown): THREE.BufferGeometry;
}

/** 生成式扫掠：以声明（截面 × 路径）取代输入几何（`ops.sweep`，与 `x.path` 同一 RMF 内核）。 */
export function applySweepOp(geometry: THREE.BufferGeometry, sweep: SweepOpDecl): THREE.BufferGeometry {
  void geometry;
  return sweepProfileAlongPath({
    outline: sweepOutlineOf(sweep),
    holes: sweep.holes,
    path: sweep.path,
    scale: sweep.scale,
    twist: sweep.twist,
    pathResample: sweep.pathResample,
    label: "ops.sweep",
  });
}

const OP_IMPLS: Readonly<Record<string, OpImpl>> = {
  sweep: {
    read: readSweep,
    apply: (geometry, decl) => applySweepOp(geometry, decl as SweepOpDecl),
  },
  subdiv: {
    read: readSubdiv,
    apply: (geometry, decl) => {
      const subdiv = decl as SubdivOpDecl;
      return subdivideGeometry(geometry, {
        levels: subdiv.levels,
        boundary: subdiv.boundary,
        ...(subdiv.cage ? { cage: subdiv.cage } : {}),
        ...(subdiv.crease ? { crease: subdiv.crease } : {}),
      });
    },
  },
  bevel: {
    read: readBevel,
    apply: (geometry, decl) => {
      const bevel = decl as BevelOpDecl;
      return applyBevel(geometry, {
        width: bevel.width,
        segments: bevel.segments,
        angle: bevel.angle,
        clampOverlap: bevel.clampOverlap,
      });
    },
  },
  cut: {
    read: readCut,
    apply: (geometry, decl) => {
      const cut = decl as CutOpDecl;
      return applyCut(geometry, { plane: cut.plane, keep: cut.keep, cap: cut.cap });
    },
  },
  deform: {
    read: readDeform,
    apply: (geometry, decl) => {
      const deform = decl as DeformOpDecl;
      return applyDeform(geometry, {
        ...(deform.bend ? { bend: deform.bend } : {}),
        ...(deform.twist ? { twist: deform.twist } : {}),
      });
    },
  },
  conform: {
    read: readConform,
    apply: (geometry, decl) => {
      const conform = decl as ConformOpDecl;
      return applyConform(geometry, { target: conform.target, offset: conform.offset, mode: conform.mode });
    },
  },
  displace: {
    read: readDisplace,
    apply: (geometry, decl) => {
      const displace = decl as DisplaceOpDecl;
      return applyDisplaceOp(geometry, {
        ...(displace.ripple ? { ripple: displace.ripple } : {}),
        ...(displace.noise ? { noise: displace.noise } : {}),
      });
    },
  },
  normals: {
    read: readNormals,
    apply: (geometry, decl) => {
      const normals = decl as NormalsOpDecl;
      return applyNormals(geometry, {
        autoSmooth: normals.autoSmooth,
        weighted: normals.weighted,
        ...(normals.mode === undefined ? {} : { mode: normals.mode }),
        ...(normals.weight === undefined ? {} : { weight: normals.weight }),
        ...(normals.threshold === undefined ? {} : { threshold: normals.threshold }),
        ...(normals.keepSharp === undefined ? {} : { keepSharp: normals.keepSharp }),
      });
    },
  },
};

/** 解析并校验 `params.ops`；未声明返回 undefined。非法一律显式抛 `ops/*` 错误码。 */
export function readOps(params: Readonly<Record<string, unknown>>, where = `params.${OPS_PARAM}`): RowOpsDecl | undefined {
  const raw = params[OPS_PARAM];
  if (raw === undefined || raw === null) return undefined;
  if (!isPlainObject(raw)) {
    fail("ops/param-invalid", `${where} 必须是对象 { sweep?: { path, profile, … }, subdiv?: { levels, boundary, crease } }`, { value: raw });
  }
  for (const key of Object.keys(raw)) {
    if (!OPS_IDS.includes(key)) {
      fail("ops/unknown-op", `${where}: 不认识的算子 "${key}"；可用 ${OPS_IDS.join(" / ")}`, { op: key });
    }
  }
  const ops: Record<string, unknown> = {};
  for (const contract of OPS_CONTRACTS) {
    const value = raw[contract.id];
    if (value === undefined || value === null) continue;
    const impl = OP_IMPLS[contract.id];
    if (!impl) {
      fail("ops/unknown-op", `${where}: 算子 "${contract.id}" 已在契约表登记但缺少实现（OP_IMPLS）`, { op: contract.id });
    }
    ops[contract.id] = impl.read(value, `${where}.${contract.id}`);
  }
  return Object.keys(ops).length > 0 ? (ops as RowOpsDecl) : undefined;
}

/** 已声明的 subdiv 级数（0 = 未开）。缺省取契约表 `subdiv.params[levels].default`。 */
export function subdivLevelsOf(ops: RowOpsDecl | undefined): number {
  const fallback = opParamDefault("subdiv", "levels") as number;
  return ops?.subdiv ? (ops.subdiv.levels ?? fallback) : 0;
}

/**
 * 对**已解析**的 ops 声明施加固定语义顺序的算子链（readOps 的结果直接复用，不重复校验）。
 * 顺序由契约表 `OPS_CONTRACTS` 的数组序决定；solidSet 零件级 ops 走这里，与节点级同一真源。
 */
export function applyOpsDecl(
  geometry: THREE.BufferGeometry,
  ops: RowOpsDecl | undefined,
): THREE.BufferGeometry {
  if (!ops) return geometry;
  let out = geometry;
  const decls = ops as Readonly<Record<string, unknown>>;
  for (const contract of OPS_CONTRACTS) {
    const decl = decls[contract.id];
    if (decl === undefined || decl === null) continue;
    const impl = OP_IMPLS[contract.id];
    if (impl) out = impl.apply(out, decl);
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
/**
 * 网格简化纯计算规则（LOD 折减侧）—— 引擎无关。
 *
 * 现状 `geometry/lod.ts` 只做「档位 + 三角预算对账」，没有「哪些边可塌、按什么优先级折减」
 * 的规则。本模块把这层判断拆成纯计算：按边长与法线偏转算塌边代价，按代价升序挑出折减候选，
 * 输出「保留顶点集 + 可塌边集 + 目标三角数」描述。
 *
 * 边界（v1 明确不做）：
 * - 不执行顶点合并 / 拓扑重写，不产多档 GLB（产物登记归切片 04）；
 * - 不创建 THREE 对象，不读运行时全局状态，同输入同输出。
 *
 * 门禁口径与 `geometry/quality.ts` 同源（`QUALITY_GATE`）：退化面积 1e-9、硬边 22°。
 * 边界边（只属一个三角）与非流形边（≥3 个三角）默认不进可塌候选；边界边仍按高代价记账，
 * 供诊断/对账时区分「不该塌」与「塌起来贵」。
 */

import { QUALITY_GATE } from "./quality.js";

const DEG = Math.PI / 180;

/** 一条无向边（顶点编号，a < b 由调用方或内部归一时保证）。 */
export interface SimplifyEdgeRef {
  readonly a: number;
  readonly b: number;
}

/** 简化候选边：塌边代价 + 塌边误差估算（单位与坐标同）。 */
export interface SimplifyEdge {
  readonly a: number;
  readonly b: number;
  /** 折减优先级，越小越先塌；边界边被附加高代价。 */
  readonly cost: number;
  /** 塌边位移上界估算（弦长 × 偏转角正弦）；0 = 完全平直。 */
  readonly collapseError: number;
}

/** 简化方案：保留顶点集 + 折减候选集 + 目标三角数。 */
export interface SimplifyPlan {
  /** 不作为任何可塌边端点的顶点（升序）——拓扑合并后必须留住的顶点。 */
  readonly keep: readonly number[];
  /** 可塌边候选（按 cost 升序，同代价按 collapseError → a → b 排序）。 */
  readonly removable: readonly SimplifyEdge[];
  /** 调用方传入的目标三角数（不钳制、不改写，超限由上层拒绝）。 */
  readonly targetTriangles: number;
}

/** 代价与折减规则参数（全部可选，缺省取门禁口径）。 */
export interface SimplifyOptions {
  /** 硬边法线夹角阈值（度），默认 22（与 QUALITY_GATE 一致）。 */
  readonly hardEdgeDegrees?: number;
  /** 退化三角面积阈值，默认 1e-9（与 QUALITY_GATE 一致）。 */
  readonly degenerateArea?: number;
  /** 法线偏转权重，默认 1；0 = 只看边长。 */
  readonly normalWeight?: number;
  /** 边界边附加代价基数（按长度放大），默认 1e3。 */
  readonly boundaryPenalty?: number;
  /** 相邻退化三角的代价折扣，默认 0.5（零面积三角优先塌掉）。 */
  readonly degenerateFactor?: number;
  /** 可塌边数上限占候选比例 0..1，默认 1。 */
  readonly maxRemovableRatio?: number;
  /** 顶点法线（xyz 扁平数组）；不传则法线偏转按 0 计，退化为纯边长排序。 */
  readonly normals?: ArrayLike<number> | null;
}

/** 单边附加条件：本边是否落在网格边界 / 是否相邻退化三角。 */
export interface SimplifyEdgeQuality extends SimplifyOptions {
  /** 该边只被一个三角引用（网格边界/接缝）。 */
  readonly boundary?: boolean;
  /** 该边至少一侧是退化三角（面积 < degenerateArea）。 */
  readonly degenerate?: boolean;
}

/** 简化层错误：稳定 code，供上层门禁/诊断归类。 */
export class SimplifyError extends Error {
  readonly code: string;
  readonly detail: unknown;
  constructor(code: string, message: string, detail?: unknown) {
    super(message);
    this.code = code;
    this.detail = detail;
  }
}

interface ResolvedParams {
  readonly hardEdgeRad: number;
  readonly degenerateArea: number;
  readonly normalWeight: number;
  readonly boundaryPenalty: number;
  readonly degenerateFactor: number;
  readonly maxRemovableRatio: number;
}

function resolveParams(options: SimplifyOptions): ResolvedParams {
  const hardEdgeDegrees = options.hardEdgeDegrees ?? QUALITY_GATE.hardEdgeDegrees;
  const degenerateArea = options.degenerateArea ?? QUALITY_GATE.degenerateArea;
  const normalWeight = options.normalWeight ?? 1;
  const boundaryPenalty = options.boundaryPenalty ?? 1e3;
  const degenerateFactor = options.degenerateFactor ?? 0.5;
  const maxRemovableRatio = options.maxRemovableRatio ?? 1;

  if (!Number.isFinite(hardEdgeDegrees) || hardEdgeDegrees <= 0) {
    throw new SimplifyError("simplify/invalid-options", "hardEdgeDegrees 必须是正有限数", { hardEdgeDegrees });
  }
  if (!Number.isFinite(degenerateArea) || degenerateArea < 0) {
    throw new SimplifyError("simplify/invalid-options", "degenerateArea 必须是非负有限数", { degenerateArea });
  }
  if (!Number.isFinite(normalWeight) || normalWeight < 0) {
    throw new SimplifyError("simplify/invalid-options", "normalWeight 必须是非负有限数", { normalWeight });
  }
  if (!Number.isFinite(boundaryPenalty) || boundaryPenalty < 0) {
    throw new SimplifyError("simplify/invalid-options", "boundaryPenalty 必须是非负有限数", { boundaryPenalty });
  }
  if (!Number.isFinite(degenerateFactor) || degenerateFactor <= 0) {
    throw new SimplifyError("simplify/invalid-options", "degenerateFactor 必须是正有限数", { degenerateFactor });
  }
  if (!Number.isFinite(maxRemovableRatio) || maxRemovableRatio < 0 || maxRemovableRatio > 1) {
    throw new SimplifyError("simplify/invalid-options", "maxRemovableRatio 必须落在 0..1", { maxRemovableRatio });
  }

  return {
    hardEdgeRad: hardEdgeDegrees * DEG,
    degenerateArea,
    normalWeight,
    boundaryPenalty,
    degenerateFactor,
    maxRemovableRatio,
  };
}

/** 顶点数（positions 三分量扁平数组）。 */
function vertexCountOf(positions: ArrayLike<number>): number {
  if (positions.length % 3 !== 0) {
    throw new SimplifyError("simplify/invalid-positions", "positions 长度必须是 3 的倍数", { length: positions.length });
  }
  return positions.length / 3;
}

function assertVertexIndex(index: number, vertexCount: number, label: string): void {
  if (!Number.isInteger(index) || index < 0 || index >= vertexCount) {
    throw new SimplifyError("simplify/invalid-edge", `顶点编号 ${label} 越界或非整数: ${String(index)}`, { label, index });
  }
}

interface EdgeMeasure {
  readonly length: number;
  readonly deviation: number;
}

/**
 * 量一条边的几何量：弦长 + 两端顶点法线夹角（弧度，0 = 平滑）。
 *
 * 法线抖动（顶点法线方向不同）越大，塌边越容易破坏折角轮廓，代价越高。
 */
function measureEdge(
  edge: SimplifyEdgeRef,
  positions: ArrayLike<number>,
  normals: ArrayLike<number> | null | undefined,
): EdgeMeasure {
  const vertexCount = vertexCountOf(positions);
  assertVertexIndex(edge.a, vertexCount, "a");
  assertVertexIndex(edge.b, vertexCount, "b");

  const dx = (positions[edge.b * 3] as number) - (positions[edge.a * 3] as number);
  const dy = (positions[edge.b * 3 + 1] as number) - (positions[edge.a * 3 + 1] as number);
  const dz = (positions[edge.b * 3 + 2] as number) - (positions[edge.a * 3 + 2] as number);
  const length = Math.hypot(dx, dy, dz);

  let deviation = 0;
  if (normals && normals.length >= vertexCount * 3) {
    const ax = normals[edge.a * 3] as number;
    const ay = normals[edge.a * 3 + 1] as number;
    const az = normals[edge.a * 3 + 2] as number;
    const bx = normals[edge.b * 3] as number;
    const by = normals[edge.b * 3 + 1] as number;
    const bz = normals[edge.b * 3 + 2] as number;
    const la = Math.hypot(ax, ay, az);
    const lb = Math.hypot(bx, by, bz);
    if (la > 1e-12 && lb > 1e-12) {
      const cos = Math.min(1, Math.max(-1, (ax * bx + ay * by + az * bz) / (la * lb)));
      deviation = Math.acos(cos);
    }
  }

  return { length, deviation };
}

/**
 * 塌边代价：以边长为主项，法线偏转按硬边阈值 22° 归一放大；退化三角折扣、边界边附加。
 *
 * 单调性：同长度下偏转越大代价越高；同偏转下越长代价越高；边界边恒高于内部边。
 *
 * @param edge     待估边（顶点编号）。
 * @param positions 顶点坐标（xyz 扁平）。
 * @param normals  顶点法线（xyz 扁平，可为空）。
 * @param quality  门禁阈值 + 本边附加条件（boundary / degenerate）。
 */
export function edgeCollapseCost(
  edge: SimplifyEdgeRef,
  positions: ArrayLike<number>,
  normals: ArrayLike<number> | null | undefined,
  quality: SimplifyEdgeQuality = {},
): number {
  const params = resolveParams(quality);
  const { length, deviation } = measureEdge(edge, positions, normals);

  // 硬边阈值做标尺：偏转 22° 即 1 倍权重，超过继续线性增长（上限 8 倍防止极端值）。
  const deviationRatio = Math.min(8, deviation / params.hardEdgeRad);
  let cost = length * (1 + params.normalWeight * deviationRatio);
  if (quality.degenerate) cost *= params.degenerateFactor;
  if (quality.boundary) cost += params.boundaryPenalty * (1 + length);
  return cost;
}

/**
 * 塌边误差估算：塌成一个顶点后，被替换顶点相对原位置的位移上界。
 *
 * 平滑内部边取「弦长 × sin(偏转/2)」，偏转为 0 时误差 0；边界边按半圆保守估计取弦长。
 */
export function edgeCollapseError(
  edge: SimplifyEdgeRef,
  positions: ArrayLike<number>,
  normals: ArrayLike<number> | null | undefined,
  quality: SimplifyEdgeQuality = {},
): number {
  const { length, deviation } = measureEdge(edge, positions, normals);
  const term = quality.boundary ? 1 : Math.sin(Math.min(deviation, Math.PI) / 2);
  return length * term;
}

/** 三角面积（与 geometry/quality.ts 同口径：0.5 × 叉积模长）。 */
function triangleArea(
  positions: ArrayLike<number>,
  a: number,
  b: number,
  c: number,
): number {
  const ax = positions[a * 3] as number;
  const ay = positions[a * 3 + 1] as number;
  const az = positions[a * 3 + 2] as number;
  const bx = (positions[b * 3] as number) - ax;
  const by = (positions[b * 3 + 1] as number) - ay;
  const bz = (positions[b * 3 + 2] as number) - az;
  const cx = (positions[c * 3] as number) - ax;
  const cy = (positions[c * 3 + 1] as number) - ay;
  const cz = (positions[c * 3 + 2] as number) - az;
  return 0.5 * Math.hypot(by * cz - bz * cy, bz * cx - bx * cz, bx * cy - by * cx);
}

interface EdgeEntry {
  readonly a: number;
  readonly b: number;
  readonly triangles: number[];
}

function edgeKey(a: number, b: number): string {
  return a < b ? `${a}|${b}` : `${b}|${a}`;
}

/**
 * 按代价排序给出折减候选集，不执行任何顶点合并。
 *
 * 规则：
 * - 候选只收「恰好被 2 个三角共享」的边；边界边（1 个三角）与非流形边（≥3 个三角）不进候选，
 *   避免塌掉接缝或制造更严重的非流形。
 * - 每条候选边的代价由 {@link edgeCollapseCost} 给出（退化三角相邻打折、硬边加权）。
 * - 一条塌边约消掉 2 个三角：`需要塌边数 = ceil((源三角数 - 目标三角数) / 2)`，
 *   再按 `maxRemovableRatio` 截断；候选不足时不补造边，由上层看 `removable.length` 对账。
 *
 * @param positions       顶点坐标（xyz 扁平，长度须为 3 的倍数）。
 * @param indices         三角索引（每 3 个一组）。
 * @param targetTriangles 目标三角数（非负；大于源三角数时无可塌边）。
 * @param options         门禁阈值与折减上限。
 */
export function planSimplification(
  positions: ArrayLike<number>,
  indices: ArrayLike<number>,
  targetTriangles: number,
  options: SimplifyOptions = {},
): SimplifyPlan {
  const params = resolveParams(options);
  const vertexCount = vertexCountOf(positions);

  if (positions.length > 0) {
    for (let i = 0; i < positions.length; i++) {
      if (!Number.isFinite(positions[i])) {
        throw new SimplifyError("simplify/invalid-positions", `positions[${i}] 不是有限数`, { index: i });
      }
    }
  }
  if (indices.length % 3 !== 0) {
    throw new SimplifyError("simplify/invalid-indices", "indices 长度必须是 3 的倍数", { length: indices.length });
  }
  if (!Number.isFinite(targetTriangles) || targetTriangles < 0) {
    throw new SimplifyError("simplify/invalid-target", "目标三角数必须是非负有限数", { targetTriangles });
  }

  const triangleCount = indices.length / 3;
  const areas = new Float64Array(triangleCount);
  const edges = new Map<string, EdgeEntry>();

  for (let tri = 0; tri < triangleCount; tri++) {
    const a = indices[tri * 3] as number;
    const b = indices[tri * 3 + 1] as number;
    const c = indices[tri * 3 + 2] as number;
    assertVertexIndex(a, vertexCount, `indices[${tri * 3}]`);
    assertVertexIndex(b, vertexCount, `indices[${tri * 3 + 1}]`);
    assertVertexIndex(c, vertexCount, `indices[${tri * 3 + 2}]`);
    areas[tri] = triangleArea(positions, a, b, c);

    for (const [x, y] of [[a, b], [b, c], [c, a]] as const) {
      const key = edgeKey(x, y);
      const entry = edges.get(key);
      const lo = x < y ? x : y;
      const hi = x < y ? y : x;
      if (entry) entry.triangles.push(tri);
      else edges.set(key, { a: lo, b: hi, triangles: [tri] });
    }
  }

  const candidates: SimplifyEdge[] = [];
  for (const entry of edges.values()) {
    if (entry.triangles.length !== 2) continue;
    const [t0, t1] = entry.triangles as [number, number];
    const degenerate = areas[t0] < params.degenerateArea || areas[t1] < params.degenerateArea;
    const quality: SimplifyEdgeQuality = { ...options, boundary: false, degenerate };
    candidates.push({
      a: entry.a,
      b: entry.b,
      cost: edgeCollapseCost(entry, positions, options.normals, quality),
      collapseError: edgeCollapseError(entry, positions, options.normals, quality),
    });
  }

  candidates.sort(
    (x, y) => x.cost - y.cost || x.collapseError - y.collapseError || x.a - y.a || x.b - y.b,
  );

  const needRemoval = Math.max(0, triangleCount - targetTriangles);
  const wantCollapse = Math.ceil(needRemoval / 2);
  const cap = Math.floor(candidates.length * params.maxRemovableRatio + 1e-9);
  const removable = candidates.slice(0, Math.min(wantCollapse, cap));

  const incident = new Uint8Array(vertexCount);
  for (const edge of removable) {
    incident[edge.a] = 1;
    incident[edge.b] = 1;
  }
  const keep: number[] = [];
  for (let vertex = 0; vertex < vertexCount; vertex++) {
    if (incident[vertex] === 0) keep.push(vertex);
  }

  return { keep, removable, targetTriangles };
}

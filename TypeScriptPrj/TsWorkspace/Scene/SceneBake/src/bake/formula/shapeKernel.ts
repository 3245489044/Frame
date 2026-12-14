/**
 * Shape 内核（C# → WASM）的加载与调用壳。
 *
 * 为什么要过一层：曲线/曲面的数学只允许存在一份（`Frame\CsharpPrj\Plate\Shape`），
 * TypeScript 负责管线策略（取点、容差、门禁、LOD），但**不重写插值**。
 * 两边各写一份的下场是漂移：同一份控制点在预览与交付里长得不一样，且没人说得清哪边是对的。
 *
 * 内存契约（与 Card.Wasm 同构）：共享线性内存里 Alloc 出输入/输出区，
 * 调 `Dispatch(op, inPtr, inLen, outPtr, outLen)`，返回 `[int32 status][int32 bytes][payload…]`。
 * status 非 0 一律当失败抛出——错误不静默降级。
 */
import { join } from "node:path";
import { pathToFileURL } from "node:url";
import { SceneBakeError } from "../../errors.js";

/** 剖面曲线的插值方法：单调三次（保形）或三次样条（C2，曲率连续）。 */
export type ProfileMethod = "monotone" | "spline";

const OP_SAMPLE_PROFILE = 1;
const OP_FIT_PROFILE = 2;
const OP_IMPLICIT_MESH = 3;
const IN_CAP = 256 * 1024;
const OUT_CAP = 4 * 1024 * 1024;
const STATUS_TEXT: Readonly<Record<number, string>> = {
  [-1]: "未知算子",
  [-2]: "载荷不合法",
  [-3]: "输出缓冲不足",
  [-4]: "输入非法",
  [-5]: "内核内部错误",
};

interface KernelApi {
  readonly GetAbiVersion: () => number;
  readonly Alloc: (bytes: number) => number;
  readonly Free: (pointer: number) => void;
  readonly Dispatch: (op: number, inPtr: number, inLen: number, outPtr: number, outLen: number) => number;
}

interface KernelHandle {
  readonly api: KernelApi;
  readonly heap: () => Uint8Array;
  readonly inPtr: number;
  readonly outPtr: number;
  readonly abiVersion: number;
}

let handle: KernelHandle | null = null;
let loadFailure: string | null = null;

/** 内核是否已就绪（未就绪时 `spline` 方法不可用，`monotone` 仍走纯 TS）。 */
export function shapeKernelReady(): boolean {
  return handle !== null;
}

/** 载入失败的原因（用于把"为什么不能用 spline"讲清楚，而不是抛一句 undefined）。 */
export function shapeKernelFailure(): string | null {
  return loadFailure;
}

/** 内核期望的 ABI 版本；与 C# `ShapeProtocol.AbiVersion` 必须同步。 */
const EXPECTED_ABI = 6;

/**
 * 载入内核。`frameworkDir` 指向 `dotnet publish -r browser-wasm` 产物里的 `_framework` 目录。
 * 重复调用是幂等的；失败只记录不抛——是否致命由用到 `spline` 的那次调用决定。
 */
export async function openShapeKernel(frameworkDir: string): Promise<boolean> {
  if (handle) return true;
  try {
    const entry = join(frameworkDir, "dotnet.js");
    const module = (await import(pathToFileURL(entry).href)) as {
      dotnet: { create: () => Promise<unknown> };
    };
    const runtime = (await module.dotnet.create()) as {
      getConfig: () => { mainAssemblyName: string };
      getAssemblyExports: (name: string) => Promise<Record<string, unknown>>;
      Module: { HEAPU8: Uint8Array };
    };
    const config = runtime.getConfig();
    const exports = await runtime.getAssemblyExports(config.mainAssemblyName);
    const ns = exports["Card"] as Record<string, unknown> | undefined;
    const wasm = ns?.["ShapeWasm"] as Record<string, unknown> | undefined;
    const api = wasm?.["ShapeKernelApi"] as KernelApi | undefined;
    if (!api) throw new Error(`产物里找不到 Card.ShapeWasm.ShapeKernelApi（实际主程序集 ${config.mainAssemblyName}）`);

    const abiVersion = api.GetAbiVersion();
    if (abiVersion !== EXPECTED_ABI) {
      throw new Error(`ABI 不匹配：内核 ${abiVersion}，本端期望 ${EXPECTED_ABI}（改过载荷布局就必须同步升版）`);
    }

    const inPtr = api.Alloc(IN_CAP);
    const outPtr = api.Alloc(OUT_CAP);
    if (!inPtr || !outPtr) throw new Error("Alloc 失败：wasm 线性内存不足");

    handle = { api, heap: () => runtime.Module.HEAPU8, inPtr, outPtr, abiVersion };
    loadFailure = null;
    return true;
  } catch (error) {
    loadFailure = error instanceof Error ? error.message : String(error);
    return false;
  }
}

/** 释放内核占用的内存（进程退出前可选调用）。 */
export function closeShapeKernel(): void {
  if (!handle) return;
  handle.api.Free(handle.inPtr);
  handle.api.Free(handle.outPtr);
  handle = null;
}

/**
 * 一次剖面采样：`rows` 行 `columns` 列（列 0 是参数 t），返回 row-major 采样结果。
 * 与 C# `ShapeKernel.SampleProfile` 的载荷布局逐字节对应。
 */
function dispatchSample(
  mode: number,
  rows: readonly number[][],
  samples: number,
  lowerBound: number,
): { rows: number; columns: number; clamped: number; data: Float64Array } {
  const kernel = handle;
  if (!kernel) {
    throw new SceneBakeError(
      "shape/kernel-unavailable",
      `三次样条需要 Shape 内核（C#/WASM），但未载入：${loadFailure ?? "未调用 openShapeKernel"}`,
      { hint: "设置环境变量 SCENEBAKE_SHAPE_WASM 指向 dotnet publish 产物的 _framework 目录" },
    );
  }

  const columns = rows[0]!.length;
  const need = 24 + rows.length * columns * 8;
  if (need > IN_CAP) {
    throw new SceneBakeError("shape/payload-too-large", `剖面载荷 ${need} B 超过输入缓冲 ${IN_CAP} B`);
  }

  const view = new DataView(new ArrayBuffer(need));
  view.setInt32(0, mode, true);
  view.setInt32(4, columns, true);
  view.setInt32(8, rows.length, true);
  view.setInt32(12, samples, true);
  view.setFloat64(16, lowerBound, true);
  let offset = 24;
  for (const row of rows) {
    for (const value of row) {
      view.setFloat64(offset, value, true);
      offset += 8;
    }
  }

  const heap = kernel.heap();
  heap.set(new Uint8Array(view.buffer), kernel.inPtr);
  const total = kernel.api.Dispatch(OP_SAMPLE_PROFILE, kernel.inPtr, need, kernel.outPtr, OUT_CAP);
  if (total < 8) {
    throw new SceneBakeError("shape/dispatch-failed", `Dispatch 返回 ${total}`);
  }

  // 注意：Dispatch 内部可能触发 wasm 内存增长，此时旧 TypedArray 会 detach，必须重新取一次视图
  const outHeap = kernel.heap();
  const header = new DataView(outHeap.buffer, kernel.outPtr, 8);
  const status = header.getInt32(0, true);
  if (status !== 0) {
    throw new SceneBakeError("shape/dispatch-failed", `内核 status=${status}（${STATUS_TEXT[status] ?? "未知"}）`);
  }

  const bodyBytes = header.getInt32(4, true);
  const body = new DataView(outHeap.buffer, kernel.outPtr + 8, bodyBytes);
  const outRows = body.getInt32(0, true);
  const outColumns = body.getInt32(4, true);
  const clamped = body.getInt32(8, true);
  const data = new Float64Array(outRows * outColumns);
  for (let i = 0; i < data.length; i++) {
    data[i] = body.getFloat64(12 + i * 8, true);
  }

  return { rows: outRows, columns: outColumns, clamped, data };
}

/**
 * C2 样条采样单条通道。
 *
 * 与单调插值的关键差别：这里**允许**局部极值（腰线收进去、腓肠肌鼓出来必须靠极值），
 * 代价是可能过冲；一旦半径被 `lowerBound` 夹住就报错，让配方作者改控制点，
 * 而不是让几何悄悄塌成平面。
 */
export function sampleProfileSpline(
  ts: readonly number[],
  values: readonly number[],
  samples: number,
  lowerBound = 0,
): number[] {
  const rows = ts.map((t, index) => [t, values[index]!]);
  const result = dispatchSample(1, rows, samples, lowerBound);
  if (result.clamped > 0) {
    throw new SceneBakeError(
      "shape/spline-clamped",
      `三次样条在 ${result.clamped} 个采样点冲过下界 ${lowerBound}（会退化成平面），请收一收控制点`,
      { samples, lowerBound, clamped: result.clamped },
    );
  }

  const out: number[] = [];
  for (let s = 0; s < result.rows; s++) out.push(result.data[s * result.columns + 1]!);
  return out;
}

/** 剖面反解请求：给目标轮廓采样点，求控制站纵坐标。 */
export interface ProfileFitRequest {
  /** 控制站参数位置（严格递增），长度 = 站点数 n */
  readonly siteT: readonly number[];
  /** 目标轮廓采样参数位置（严格递增），长度 = m */
  readonly targetT: readonly number[];
  /** 目标轮廓采样值，长度 = m */
  readonly targetV: readonly number[];
  /** 二阶差分正则的相对权重（0 = 纯插值，越大越平滑） */
  readonly lambda?: number;
  /** 纵坐标下界（半径类剖面传 0，避免样条过冲出负半径） */
  readonly lowerBound?: number;
  readonly maxIterations?: number;
}

export interface ProfileFitResult {
  readonly sites: number[];
  readonly residuals: number[];
  readonly rms: number;
  readonly maxAbsResidual: number;
  readonly clamped: number;
  readonly freeSites: number;
  readonly lambdaEffective: number;
}

/**
 * 剖面反解（C# `ProfileFit.Fit`）。
 *
 * 这是 L1 的入口：把「目测轮廓」变成「控制站数值」。残差直接以米报出，
 * 所以「像不像」第一次有了可比的数字，而不是继续靠肉眼试参。
 */
export function fitProfile(request: ProfileFitRequest): ProfileFitResult {
  const kernel = handle;
  if (!kernel) {
    throw new SceneBakeError(
      "shape/kernel-unavailable",
      `轮廓反解需要 Shape 内核（C#/WASM），但未载入：${loadFailure ?? "未调用 openShapeKernel"}`,
      { hint: "设置环境变量 SCENEBAKE_SHAPE_WASM 指向 dotnet publish 产物的 _framework 目录" },
    );
  }

  const n = request.siteT.length;
  const m = request.targetT.length;
  if (n < 2 || m < 2 || request.targetV.length !== m) {
    throw new SceneBakeError("shape/fit-invalid", `反解输入不合法：站点 ${n} 个，目标点 ${m} 个，目标值 ${request.targetV.length} 个`);
  }

  const lambda = request.lambda ?? 1e-3;
  const lowerBound = request.lowerBound ?? 0;
  const maxIterations = request.maxIterations ?? n;
  const need = 28 + (n + 2 * m) * 8;
  if (need > IN_CAP) {
    throw new SceneBakeError("shape/payload-too-large", `反解载荷 ${need} B 超过输入缓冲 ${IN_CAP} B`);
  }

  const view = new DataView(new ArrayBuffer(need));
  view.setInt32(0, n, true);
  view.setInt32(4, m, true);
  view.setInt32(8, maxIterations, true);
  view.setFloat64(12, lambda, true);
  view.setFloat64(20, lowerBound, true);
  let offset = 28;
  for (const t of request.siteT) {
    view.setFloat64(offset, t, true);
    offset += 8;
  }
  for (const t of request.targetT) {
    view.setFloat64(offset, t, true);
    offset += 8;
  }
  for (const v of request.targetV) {
    view.setFloat64(offset, v, true);
    offset += 8;
  }

  const heap = kernel.heap();
  heap.set(new Uint8Array(view.buffer), kernel.inPtr);
  const total = kernel.api.Dispatch(OP_FIT_PROFILE, kernel.inPtr, need, kernel.outPtr, OUT_CAP);
  if (total < 8) {
    throw new SceneBakeError("shape/dispatch-failed", `Dispatch 返回 ${total}`);
  }

  // 注意：Dispatch 内部可能触发 wasm 内存增长，此时旧 TypedArray 会 detach，必须重新取一次视图
  const outHeap = kernel.heap();
  const header = new DataView(outHeap.buffer, kernel.outPtr, 8);
  const status = header.getInt32(0, true);
  if (status !== 0) {
    throw new SceneBakeError(
      "shape/fit-diverged",
      `反解失败 status=${status}（${STATUS_TEXT[status] ?? "未知"}）；常见原因是站点多于目标点、目标点参数与站点范围不重叠`,
    );
  }

  const bodyBytes = header.getInt32(4, true);
  const body = new DataView(outHeap.buffer, kernel.outPtr + 8, bodyBytes);
  const outN = body.getInt32(0, true);
  const clamped = body.getInt32(4, true);
  const freeSites = body.getInt32(8, true);
  const rms = body.getFloat64(12, true);
  const maxAbsResidual = body.getFloat64(20, true);
  const lambdaEffective = body.getFloat64(28, true);

  const sites: number[] = [];
  for (let i = 0; i < outN; i++) sites.push(body.getFloat64(36 + i * 8, true));
  const residuals: number[] = [];
  for (let i = 0; i < m; i++) residuals.push(body.getFloat64(36 + outN * 8 + i * 8, true));

  return { sites, residuals, rms, maxAbsResidual, clamped, freeSites, lambdaEffective };
}

/** 隐式基本体种类；数值与 C# `PlateShape.Implicit.PrimKind` 一一对应。 */
export type ImplicitPrimKind = "sphere" | "ellipsoid" | "capsule" | "roundedBox" | "prism" | "loft" | "sectionLoft" | "paint";
/** 累积算子；数值与 C# `PlateShape.Implicit.BlendOp` 一一对应。 */
export type ImplicitBlendOp = "union" | "smoothUnion" | "subtract" | "smoothSubtract" | "intersect";

const PRIM_KIND_CODE: Readonly<Record<ImplicitPrimKind, number>> = {
  sphere: 0,
  ellipsoid: 1,
  capsule: 2,
  roundedBox: 3,
  prism: 4,
  loft: 5,
  sectionLoft: 6,
  paint: 7,
};
const BLEND_OP_CODE: Readonly<Record<ImplicitBlendOp, number>> = {
  union: 0,
  smoothUnion: 1,
  subtract: 2,
  smoothSubtract: 3,
  intersect: 4,
};

/**
 * 一个隐式基本体。`params` 按种类解释，与 C# `Prim.P0..P5` 同位：
 * sphere `[r]`；ellipsoid `[rx, ry, rz]`；capsule `[ax, ay, az, r]`（端点相对中心）；
 * roundedBox `[hx, hy, hz, r]`；prism `[轮廓起始索引, 点数, 半深度]`（索引指向请求里的 `contour`）；
 * loft `[站表起始索引, 点数(=2×站数), 0, 法向外扩]`（站表也指向 `contour`，每站占两点：`(y,cz)` + `(rx,rz)`）；
 * sectionLoft `[站表起始索引, 站数, 每站环点数, 法向外扩]`（每站占 `1+N` 个轮廓点：`(y,cz)` + N 个 `(dx,dz)`）。
 */
export interface ImplicitPrim {
  readonly kind: ImplicitPrimKind;
  readonly op: ImplicitBlendOp;
  /** 主导分区材质标签；等值面上的顶点继承最近基本体的标签。 */
  readonly label: number;
  readonly center: readonly [number, number, number];
  readonly params: readonly number[];
  /** 平滑并/差的过渡带宽度（m）；非平滑算子忽略。 */
  readonly k?: number;
}

export interface ImplicitMeshRequest {
  /** 每个轴的格数；48–96 是人物细节的常用档，越高越贵（顶点≈表面积/格距²）。 */
  readonly resolution: number;
  readonly prims: readonly ImplicitPrim[];
  /**
   * 2D 轮廓点池（扁平顺序即为 `prism` 的 `params[0]` 索引基准）。
   * 这些点通常直接来自 L1 反解/实测轮廓——不是再让作者手填一堆圆。
   */
  readonly contour?: readonly (readonly [number, number])[];
  /** 提取的等值面值，默认 0（严格按距离零点）。 */
  readonly iso?: number;
  readonly min: readonly [number, number, number];
  readonly max: readonly [number, number, number];
}

export interface ImplicitMeshResult {
  /** 顶点位置，扁平 `x,y,z`。 */
  readonly positions: Float64Array;
  /** 顶点法线（梯度反向归一化），扁平 `x,y,z`。 */
  readonly normals: Float64Array;
  /** 顶点主导材质标签，长度 = 顶点数。 */
  readonly labels: Int32Array;
  readonly indices: Int32Array;
  readonly vertexCount: number;
  readonly triangleCount: number;
}

/**
 * 隐式装配：基本体折叠成距离场，再提等值面（C# `SurfaceNets`）。
 *
 * L2 的意义不是「更好看的球」：并/差让「球被眼睑围住、只从杏仁裂露出」
 * 这种**可见性裁剪**第一次可表达——闭合壳并排只能鼓出来或被吞掉。
 * 材质标签随顶点走，分区不再靠叠几何层，接缝也就不存在。
 */
export function buildImplicitMesh(request: ImplicitMeshRequest): ImplicitMeshResult {
  const kernel = handle;
  if (!kernel) {
    throw new SceneBakeError(
      "shape/kernel-unavailable",
      `隐式装配需要 Shape 内核（C#/WASM），但未载入：${loadFailure ?? "未调用 openShapeKernel"}`,
      { hint: "设置环境变量 SCENEBAKE_SHAPE_WASM 指向 dotnet publish 产物的 _framework 目录" },
    );
  }

  const res = Math.trunc(request.resolution);
  if (res < 4 || res > 256) {
    throw new SceneBakeError("shape/fit-invalid", `隐式网格分辨率 ${res} 超出 4..256`);
  }
  if (request.prims.length === 0 || request.prims.length > 512) {
    throw new SceneBakeError("shape/fit-invalid", `基本体数量 ${request.prims.length} 超出 1..512`);
  }

  const need = 68 + request.prims.length * 92 + (request.contour?.length ?? 0) * 16;
  if (need > IN_CAP) {
    throw new SceneBakeError("shape/payload-too-large", `隐式载荷 ${need} B 超过输入缓冲 ${IN_CAP} B`);
  }

  const contour = request.contour ?? [];
  const view = new DataView(new ArrayBuffer(need));
  view.setInt32(0, res, true);
  view.setInt32(4, request.prims.length, true);
  view.setInt32(8, contour.length, true);
  view.setFloat64(12, request.iso ?? 0, true);
  let offset = 20;
  for (let i = 0; i < 3; i++) {
    view.setFloat64(offset, request.min[i]!, true);
    offset += 8;
  }
  for (let i = 0; i < 3; i++) {
    view.setFloat64(offset, request.max[i]!, true);
    offset += 8;
  }

  for (const prim of request.prims) {
    view.setInt32(offset, PRIM_KIND_CODE[prim.kind], true);
    view.setInt32(offset + 4, BLEND_OP_CODE[prim.op], true);
    view.setInt32(offset + 8, Math.trunc(prim.label), true);
    view.setFloat64(offset + 12, prim.k ?? 0, true);
    view.setFloat64(offset + 20, prim.center[0], true);
    view.setFloat64(offset + 28, prim.center[1], true);
    view.setFloat64(offset + 36, prim.center[2], true);
    for (let i = 0; i < 6; i++) {
      view.setFloat64(offset + 44 + i * 8, prim.params[i] ?? 0, true);
    }
    offset += 92;
  }

  for (const point of contour) {
    view.setFloat64(offset, point[0], true);
    view.setFloat64(offset + 8, point[1], true);
    offset += 16;
  }

  const heap = kernel.heap();
  heap.set(new Uint8Array(view.buffer), kernel.inPtr);
  const total = kernel.api.Dispatch(OP_IMPLICIT_MESH, kernel.inPtr, need, kernel.outPtr, OUT_CAP);
  if (total < 8) {
    throw new SceneBakeError("shape/dispatch-failed", `Dispatch 返回 ${total}`);
  }

  // 注意：Dispatch 内部可能触发 wasm 内存增长，此时旧 TypedArray 会 detach，必须重新取一次视图
  const outHeap = kernel.heap();
  const header = new DataView(outHeap.buffer, kernel.outPtr, 8);
  const status = header.getInt32(0, true);
  if (status !== 0) {
    const detail =
      status === -3
        ? `输出缓冲不足（${OUT_CAP} B）：把 resolution 调低，或把网格拆成多个包围盒分别提取`
        : STATUS_TEXT[status] ?? "未知";
    throw new SceneBakeError("shape/dispatch-failed", `隐式装配失败 status=${status}（${detail}）`);
  }

  const bodyBytes = header.getInt32(4, true);
  const body = new DataView(outHeap.buffer, kernel.outPtr + 8, bodyBytes);
  const vertexCount = body.getInt32(0, true);
  const triangleCount = body.getInt32(4, true);

  const positions = new Float64Array(vertexCount * 3);
  const normals = new Float64Array(vertexCount * 3);
  let read = 8;
  for (let i = 0; i < positions.length; i++) {
    positions[i] = body.getFloat64(read, true);
    read += 8;
  }
  for (let i = 0; i < normals.length; i++) {
    normals[i] = body.getFloat64(read, true);
    read += 8;
  }
  const labels = new Int32Array(vertexCount);
  for (let i = 0; i < vertexCount; i++) {
    labels[i] = body.getInt32(read, true);
    read += 4;
  }
  const indices = new Int32Array(triangleCount * 3);
  for (let i = 0; i < indices.length; i++) {
    indices[i] = body.getInt32(read, true);
    read += 4;
  }

  return { positions, normals, labels, indices, vertexCount, triangleCount };
}


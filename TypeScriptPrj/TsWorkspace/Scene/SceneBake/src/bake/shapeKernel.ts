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
import { SceneBakeError } from "../errors.js";

/** 剖面曲线的插值方法：单调三次（保形）或三次样条（C2，曲率连续）。 */
export type ProfileMethod = "monotone" | "spline";

const OP_SAMPLE_PROFILE = 1;
const IN_CAP = 64 * 1024;
const OUT_CAP = 512 * 1024;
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
const EXPECTED_ABI = 1;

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

  const header = new DataView(heap.buffer, kernel.outPtr, 8);
  const status = header.getInt32(0, true);
  if (status !== 0) {
    throw new SceneBakeError("shape/dispatch-failed", `内核 status=${status}（${STATUS_TEXT[status] ?? "未知"}）`);
  }

  const bodyBytes = header.getInt32(4, true);
  const body = new DataView(heap.buffer, kernel.outPtr + 8, bodyBytes);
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

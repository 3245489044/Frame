#!/usr/bin/env node
/**
 * PowerShell 的唯一下层入口。
 *
 * 纪律（与仓库 Invoke 层同构）：
 * - 只做参数解析与转发，不做业务判断；业务判断在 actions/* 里。
 * - 标准输出只有一行 JSON（ActionResult 信封），日志走 stderr。
 * - 退出码：0 = success，1 = failure，2 = 用法错误 / 未捕获异常。
 */

import { resolve } from "node:path";
import { pathToFileURL } from "node:url";
import { exists, readJson, writeJsonAtomic } from "./io.js";
import { SceneBakeError, toFailure } from "./errors.js";
import { type ActionResult, failure } from "./actions/types.js";
import { type PlanParams, runPlan } from "./actions/plan.js";
import { type BakeParams, runBake } from "./actions/bake.js";
import { type PreviewParams, runPreview } from "./actions/preview.js";
import { type CheckParams, runCheck } from "./actions/check.js";
import { type CatalogParams, runCatalog } from "./actions/catalog.js";
import { type BatchParams, runBatch } from "./actions/batch.js";
import { type KindsParams, runKinds } from "./actions/kinds.js";
import { type BakeItemParams, runBakeItem } from "./actions/item.js";
import { openShapeKernel, shapeKernelFailure, shapeKernelReady } from "./bake/formula/shapeKernel.js";

const ACTIONS = ["plan", "bake", "preview", "check", "catalog", "batch", "kinds", "bake-item"] as const;
type ActionName = (typeof ACTIONS)[number];
type ActionOutcome = ActionResult | Promise<ActionResult>;

const USAGE = [
  "用法: scene-bake <action> --in <params.json> [--out <result.json>]",
  `action: ${ACTIONS.join(" | ")}`,
  "退出码: 0 成功 / 1 业务失败 / 2 用法错误或异常",
].join("\n");

function parseArgs(argv: readonly string[]): { action: ActionName; paramsPath: string; outPath?: string } {
  const action = argv[0];
  if (!action || !ACTIONS.includes(action as ActionName)) {
    throw new SceneBakeError("cli/usage", `未知动作: ${String(action)}\n${USAGE}`);
  }

  let paramsPath: string | undefined;
  let outPath: string | undefined;
  for (let index = 1; index < argv.length; index++) {
    const flag = argv[index];
    const value = argv[index + 1];
    if (flag === "--in") {
      paramsPath = value;
      index++;
    } else if (flag === "--out") {
      outPath = value;
      index++;
    } else {
      throw new SceneBakeError("cli/usage", `未知参数: ${flag}\n${USAGE}`);
    }
  }

  if (!paramsPath) throw new SceneBakeError("cli/usage", `缺少 --in\n${USAGE}`);
  const resolvedIn = resolve(paramsPath);
  if (!exists(resolvedIn)) {
    throw new SceneBakeError("cli/usage", `参数文件不存在: ${resolvedIn}`);
  }
  return { action: action as ActionName, paramsPath: resolvedIn, ...(outPath ? { outPath: resolve(outPath) } : {}) };
}

/** 单点转发：action 名 → 实现。新增 action 必须同时登记 ACTIONS 与本 switch。 */
export function dispatch(action: ActionName, params: unknown): ActionOutcome {
  switch (action) {
    case "plan":
      return runPlan(params as PlanParams);
    case "bake":
      return runBake(params as BakeParams);
    case "preview":
      return runPreview(params as PreviewParams);
    case "check":
      return runCheck(params as CheckParams);
    case "catalog":
      return runCatalog(params as CatalogParams);
    case "batch":
      return runBatch(params as BatchParams);
    case "kinds":
      return runKinds(params as KindsParams);
    case "bake-item":
      return runBakeItem(params as BakeItemParams);
    default:
      throw new SceneBakeError("cli/usage", `未知动作: ${String(action)}`);
  }
}

async function main(argv: readonly string[]): Promise<number> {
  let outPath: string | undefined;
  let result: ActionResult;
  try {
    const parsed = parseArgs(argv);
    outPath = parsed.outPath;
    const params = readJson<unknown>(parsed.paramsPath);
    // Shape 内核（C#/WASM）只在配方真的用到 `profile.method:"spline"` 时才必须存在：
    // 这里**尽量**载入，载入失败不致命，由用到它的那次调用抛 shape/kernel-unavailable。
    const frameworkDir = process.env["SCENEBAKE_SHAPE_WASM"];
    if (frameworkDir && !shapeKernelReady()) {
      const ok = await openShapeKernel(frameworkDir);
      if (!ok) process.stderr.write(`[scene-bake] Shape 内核未载入：${shapeKernelFailure()}\n`);
    }
    result = await dispatch(parsed.action, params);
  } catch (error) {
    const issue = toFailure(error);
    result = failure(issue.message, [issue]);
  }

  process.stdout.write(`${JSON.stringify(result)}\n`);
  if (outPath) writeJsonAtomic(outPath, result);
  // 用法错误（cli/*）按工具链语义归 2：它不是「产物不合格」，而是「没跑起来」。
  if (result.status === "success") return 0;
  return result.errors.some((issue) => issue.code.startsWith("cli/")) ? 2 : 1;
}

const entry = process.argv[1] ? pathToFileURL(process.argv[1]).href : "";
if (import.meta.url === entry) {
  main(process.argv.slice(2)).then(
    (code) => {
      process.exitCode = code;
    },
    (error: unknown) => {
      process.stderr.write(`${String(error)}\n`);
      process.exitCode = 2;
    },
  );
}

export { main };

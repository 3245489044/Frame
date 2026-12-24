/**
 * 单件聚合报告。
 *
 * 此前单件闭环在 workDir 内散落多份 JSON：plan / diagnostics / build / check /
 * preview / _manifest。它们只是同一件资产的不同切片，现在统一收敛成一份
 * `report.json`：
 * - 分阶段段（plan / build / preview / check / manifest）作为顶层命名空间；
 * - 凭据字段（digest、planHash、glbSha256、previewHash、verdict、stats、warnings）
 *   平铺到顶层，供 batch 缓存判定与 catalog 扫描直接读取；
 * - 不再单独写 plan.json / diagnostics.json / build.json / check.json / preview.json。
 *
 * 注意：子进程隔离用的临时信封写在系统临时目录（`os.tmpdir()`），跑完即清，
 * 不进交付的 work 目录，也不并入聚合报告——工作目录里的 JSON 凭据只有这一份 report.json。
 */

import { join, resolve } from "node:path";
import { rmSync } from "node:fs";
import { writeJsonAtomic, exists, readJson } from "../io.js";
import type { ActionIssue } from "./types.js";

export const REPORT_SCHEMA = "scene-item-report/v1";
export const REPORT_FILE_NAME = "report.json";

/** 外部引用段（B1-3）：无 xref 的配方不写该字段（存量报告字节不变）。 */
export interface ItemReportXref {
  readonly proxyUsed: boolean;
  readonly entries: readonly {
    readonly asset: string;
    readonly lockedHash: string | null;
    readonly actualHash: string | null;
    readonly state: "locked" | "follow" | "proxy";
    readonly proxyUsed: boolean;
  }[];
}

/** 单件报告顶层结构（段内字段保留原各 schema 命名，便于对账）。 */
export interface ItemReport {
  readonly schema: typeof REPORT_SCHEMA;
  readonly name: string;
  readonly stage: "plan" | "bake" | "preview" | "done";
  readonly ok: boolean;
  readonly verdict?: string;
  /** 缓存凭据：配方摘要 + 各产物哈希。 */
  readonly digest?: string;
  readonly recipeHash?: string;
  readonly planHash?: string;
  readonly glbPath?: string;
  readonly glbSha256?: string;
  readonly previewHash?: string;
  readonly recipePath?: string;
  readonly stats?: Record<string, number>;
  readonly errors: ActionIssue[];
  readonly warnings: ActionIssue[];
  readonly plan?: unknown;
  readonly build?: unknown;
  readonly preview?: unknown;
  readonly check?: unknown;
  readonly xref?: ItemReportXref;
}

/** 报告文件绝对路径。 */
export function reportPath(workDir: string): string {
  return join(resolve(workDir), REPORT_FILE_NAME);
}

/** 向后兼容：旧分片文件名（plan / diagnostics / build / preview / check / manifest）。 */
const LEGACY_SLICE_NAMES = [
  "plan.json",
  "diagnostics.json",
  "build.json",
  "preview.json",
  "check.json",
  "_manifest.json",
] as const;

/**
 * 落盘聚合报告（原子写），并清理同目录下被吞并的旧分片。
 *
 * 旧分片是上一版链路在同一 workDir 散落的产物；收敛后只保留 report.json 一份，
 * 避免目录里同时存在新报告与过期分片造成误读。
 */
export function writeReport(workDir: string, report: ItemReport): void {
  writeJsonAtomic(reportPath(workDir), report);
  for (const name of LEGACY_SLICE_NAMES) {
    const slice = join(resolve(workDir), name);
    if (exists(slice)) {
      try {
        rmSync(slice);
      } catch {
        /* 分片删除失败不阻断主流程；旧文件留着也不会被新读取方引用。 */
      }
    }
  }
}

/** 读取聚合报告；不存在或损坏返回 null（缓存未命中走重烘）。 */
export function readReport(workDir: string): ItemReport | null {
  const path = reportPath(workDir);
  if (!exists(path)) return null;
  try {
    return readJson<ItemReport>(path);
  } catch {
    return null;
  }
}

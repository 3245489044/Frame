/**
 * 文件 I/O 纪律：所有落地一律「写临时文件 → rename」，保证失败时目标路径没有半截文件。
 * 目录创建显式递归；读取只接受 UTF-8 JSON。
 */

import {
  copyFileSync,
  existsSync,
  linkSync,
  mkdirSync,
  readFileSync,
  renameSync,
  rmSync,
  statSync,
  writeFileSync,
} from "node:fs";
import { dirname, join } from "node:path";
import { SceneBakeError } from "./errors.js";
import { stableStringifyPretty } from "./hash.js";

export function ensureDir(path: string): void {
  mkdirSync(path, { recursive: true });
}

export function ensureDirFor(filePath: string): void {
  ensureDir(dirname(filePath));
}

export function exists(path: string): boolean {
  return existsSync(path);
}

export function readText(path: string): string {
  if (!existsSync(path)) {
    throw new SceneBakeError("io/missing", `文件不存在: ${path}`, { path });
  }
  return readFileSync(path, "utf8");
}

export function readJson<T = unknown>(path: string): T {
  const text = readText(path);
  try {
    return JSON.parse(text) as T;
  } catch (error) {
    throw new SceneBakeError(
      "io/json-invalid",
      `JSON 解析失败: ${path}`,
      { path, cause: error instanceof Error ? error.message : String(error) },
    );
  }
}

export function readBytes(path: string): Uint8Array {
  if (!existsSync(path)) {
    throw new SceneBakeError("io/missing", `文件不存在: ${path}`, { path });
  }
  return readFileSync(path);
}

function atomicWrite(path: string, data: string | Uint8Array): void {
  ensureDirFor(path);
  const tmp = `${path}.tmp`;
  writeFileSync(tmp, data);
  renameSync(tmp, path);
}

export function writeJsonAtomic(path: string, value: unknown): void {
  atomicWrite(path, stableStringifyPretty(value));
}

export function writeBytesAtomic(path: string, data: Uint8Array): void {
  atomicWrite(path, data);
}

export function removeIfExists(path: string): void {
  if (existsSync(path)) rmSync(path, { recursive: true, force: true });
}

export function fileSize(path: string): number {
  return statSync(path).size;
}

export function isDirectory(path: string): boolean {
  return existsSync(path) && statSync(path).isDirectory();
}

/**
 * 发布缓存产物：优先硬链接（同盘零拷贝），跨盘/权限失败退化为复制。
 * 先写临时名再 rename，保证目标要么不存在要么完整。
 */
export function publishFile(source: string, target: string): void {
  ensureDirFor(target);
  const tmp = `${target}.tmp`;
  if (existsSync(tmp)) rmSync(tmp, { force: true });
  try {
    linkSync(source, tmp);
  } catch {
    copyFileSync(source, tmp);
  }
  renameSync(tmp, target);
}

export function joinPath(...parts: string[]): string {
  return join(...parts);
}

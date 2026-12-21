/**
 * 内容寻址产物缓存（DDC, Derived Data Cache）—— 构建期增量烘焙的物理层。
 *
 * 键 = `contentAddressKey({ kind: "bake", input: 配方源摘要, params: { surface }, builderVersion })`，
 * 与运行时 LOD 链共用 `scene-framework/cache/contentAddress` 的同一算法与同一版本表：
 * 改配方 / 改表面层口径 / 改生成器版本 → 键变；只改输出目录、机器名、时间 → 键不变。
 *
 * 存储布局（每条目一个目录，文件内容按相对路径原样保真）：
 *   <root>/<kind>/v1/<digest>/record.json   ← 清单（文件相对路径 + sha256 + 字节数 + 元信息）
 *   <root>/<kind>/v1/<digest>/files/<rel…>  ← 产物文件快照
 *
 * 命中条件：record.json 可读、schema 匹配、清单里的每个文件都存在且字节数一致；
 * 任一缺失按 miss 处理（半截缓存不可信）。
 *
 * 位置：`SceneBake/src/cache/ddc.ts`。
 */

import { copyFileSync, readdirSync, statSync } from "node:fs";
import { join, relative, resolve, sep } from "node:path";
import { CONTENT_BUILDERS, contentAddressOf } from "scene-framework";
import { sha256Hex } from "../hash.js";
import { ensureDir, ensureDirFor, exists, readBytes, readJson, removeIfExists, writeJsonAtomic } from "../io.js";

export const DDC_RECORD_SCHEMA = "scene-bake-ddc/v1" as const;

export interface DdcRecordFile {
  /** 相对 workDir 的路径（统一用 `/` 分隔，跨平台稳定）。 */
  readonly path: string;
  readonly sha256: string;
  readonly bytes: number;
}

export interface DdcRecord {
  readonly schema: typeof DDC_RECORD_SCHEMA;
  readonly key: string;
  readonly kind: string;
  readonly builderVersion: string;
  readonly inputHash: string;
  readonly paramsHash: string;
  readonly createdAt: number;
  readonly files: readonly DdcRecordFile[];
  readonly meta: Record<string, unknown>;
}

export interface DdcStats {
  readonly hits: number;
  readonly misses: number;
  readonly stores: number;
  readonly entries: number;
}

export interface ContentAddressedStoreOptions {
  readonly root: string;
  /** 产物类别；缺省 `bake`（对应 `CONTENT_BUILDERS.bake`）。 */
  readonly kind?: string;
}

export interface DdcKeyParts {
  readonly key: string;
  readonly digest: string;
  readonly kind: string;
  readonly builderVersion: string;
  readonly inputHash: string;
  readonly paramsHash: string;
}

function normalizeSlash(path: string): string {
  return path.split(sep).join("/");
}

function walkFiles(root: string, current = root, out: string[] = []): string[] {
  if (!exists(current)) return out;
  for (const name of readdirSync(current).sort()) {
    const full = join(current, name);
    const stat = statSync(full);
    if (stat.isDirectory()) walkFiles(root, full, out);
    else if (stat.isFile()) out.push(normalizeSlash(relative(root, full)));
  }
  return out;
}

export class ContentAddressedStore {
  readonly root: string;
  readonly kind: string;
  private hitCount = 0;
  private missCount = 0;
  private storeCount = 0;

  constructor(options: ContentAddressedStoreOptions) {
    if (!options.root) throw new Error("ContentAddressedStore: root 不能为空");
    this.root = resolve(options.root);
    this.kind = options.kind ?? "bake";
  }

  /** 计算内容寻址键（供 batch 预检 / 存储两处共用同一份，不重复拼参数）。 */
  keyFor(inputHash: string, params?: unknown, builderVersion?: string): DdcKeyParts {
    const address = contentAddressOf({
      kind: this.kind,
      input: inputHash,
      params: params ?? null,
      builderVersion: builderVersion ?? (CONTENT_BUILDERS as Readonly<Record<string, string>>)[this.kind],
    });
    const paramsHash = sha256Hex(JSON.stringify(params ?? null));
    return {
      key: address.key,
      digest: address.digest,
      kind: this.kind,
      builderVersion: address.builderVersion,
      inputHash,
      paramsHash,
    };
  }

  private entryDir(key: string): string {
    const address = key.includes("/v1:") ? key.slice(key.indexOf("/v1:") + 4) : key;
    return join(this.root, this.kind, "v1", address);
  }

  /** 查缓存：命中返回记录；缺文件 / 字节数不符按 miss（并把损坏条目记入 miss）。 */
  lookup(key: string): DdcRecord | null {
    const dir = this.entryDir(key);
    const recordPath = join(dir, "record.json");
    if (!exists(recordPath)) {
      this.missCount += 1;
      return null;
    }
    let record: DdcRecord;
    try {
      record = readJson<DdcRecord>(recordPath);
    } catch {
      this.missCount += 1;
      return null;
    }
    if (record.schema !== DDC_RECORD_SCHEMA || record.key !== key) {
      this.missCount += 1;
      return null;
    }
    for (const file of record.files) {
      const stored = join(dir, "files", ...file.path.split("/"));
      if (!exists(stored) || statSync(stored).size !== file.bytes) {
        this.missCount += 1;
        return null;
      }
    }
    this.hitCount += 1;
    return record;
  }

  /**
   * 把产物目录快照进缓存（外加目录外的产物，如发布到 modelsDir 的 GLB）；返回写入的记录。
   * `extraFiles[].archivePath` 是快照内的相对路径（还原时由 `extraTargets` 决定落点）。
   * files 为空时抛错（空快照不值得入缓存）。
   */
  storeDirectory(
    key: string,
    sourceDir: string,
    meta: Record<string, unknown> = {},
    extraFiles: readonly { readonly archivePath: string; readonly sourcePath: string }[] = [],
  ): DdcRecord {
    const sourceRoot = resolve(sourceDir);
    const paths = walkFiles(sourceRoot).filter((path) => path !== "record.json");
    if (paths.length === 0 && extraFiles.length === 0) {
      throw new Error(`ContentAddressedStore: 产物目录为空，拒绝入缓存: ${sourceRoot}`);
    }
    const dir = this.entryDir(key);
    const filesDir = join(dir, "files");
    removeIfExists(filesDir);
    const files: DdcRecordFile[] = [];
    const snapshotInto = (path: string, source: string): void => {
      if (!exists(source)) throw new Error(`ContentAddressedStore: 待入缓存的文件不存在: ${source}`);
      const target = join(filesDir, ...path.split("/"));
      ensureDirFor(target);
      copyFileSync(source, target);
      const bytes = statSync(target).size;
      files.push({ path, sha256: sha256Hex(readBytes(target)), bytes });
    };
    for (const path of paths) snapshotInto(path, join(sourceRoot, ...path.split("/")));
    for (const extra of extraFiles) snapshotInto(extra.archivePath, resolve(extra.sourcePath));
    const record: DdcRecord = {
      schema: DDC_RECORD_SCHEMA,
      key,
      kind: this.kind,
      builderVersion: (CONTENT_BUILDERS as Readonly<Record<string, string>>)[this.kind] ?? "unknown",
      inputHash: meta["inputHash"] === undefined ? "" : String(meta["inputHash"]),
      paramsHash: meta["paramsHash"] === undefined ? "" : String(meta["paramsHash"]),
      createdAt: Date.now(),
      files,
      meta,
    };
    ensureDir(dir);
    writeJsonAtomic(join(dir, "record.json"), record);
    this.storeCount += 1;
    return record;
  }

  /**
   * 从缓存还原（会清空目标目录里的旧产物，避免新旧混杂）。
   * `extraTargets` 把清单里特定的 archivePath 落到目录外目标（例如 `__model__.glb` → modelsDir/<name>.glb）。
   */
  restore(key: string, targetDir: string, extraTargets: Readonly<Record<string, string>> = {}): boolean {
    const dir = this.entryDir(key);
    const recordPath = join(dir, "record.json");
    if (!exists(recordPath)) return false;
    const record = readJson<DdcRecord>(recordPath);
    const targetRoot = resolve(targetDir);
    ensureDir(targetRoot);
    for (const name of readdirSync(targetRoot)) removeIfExists(join(targetRoot, name));
    for (const file of record.files) {
      const stored = join(dir, "files", ...file.path.split("/"));
      const external = extraTargets[file.path];
      const target = external ? resolve(external) : join(targetRoot, ...file.path.split("/"));
      ensureDirFor(target);
      copyFileSync(stored, target);
    }
    return true;
  }

  /** 已落盘的缓存条目数（诊断用）。 */
  entryCount(): number {
    const kindDir = join(this.root, this.kind, "v1");
    if (!exists(kindDir)) return 0;
    return readdirSync(kindDir).filter((name) => exists(join(kindDir, name, "record.json"))).length;
  }

  stats(): DdcStats {
    return {
      hits: this.hitCount,
      misses: this.missCount,
      stores: this.storeCount,
      entries: this.entryCount(),
    };
  }
}
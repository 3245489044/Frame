/**
 * 资产 ID、覆盖集与实例解析（IR 内核 · 资产层）。
 *
 * 对应 Blender 的 ID 数据块 + Library Overrides：
 *  - `AssetId`（`namespace/name@version`）是可引用的稳定身份，不依赖文件相对路径；
 *  - `OverrideSet` 是「路径 → 值」的局部覆盖，命名属性路径如
 *    `params.size.0`、`params.modifiers[1].params.gap`、`material.surface.roughness`；
 *  - `resolveAsset` 把「源资产 + 覆盖集」合成求值输入，源资产本身不被修改。
 *
 * 路径语法：点分段 + `[index]` 下标；写入时沿路径做结构共享拷贝，未命中的分支原样复用。
 */

export interface AssetId {
  readonly namespace: string;
  readonly name: string;
  readonly version?: string;
}

const ASSET_ID = /^([A-Za-z0-9_-]+)\/([A-Za-z0-9_.-]+?)(?:@([A-Za-z0-9_.-]+))?$/;

export function parseAssetId(text: string): AssetId | null {
  const match = ASSET_ID.exec(text.trim());
  if (!match) return null;
  return { namespace: match[1]!, name: match[2]!, ...(match[3] === undefined ? {} : { version: match[3] }) };
}

export function formatAssetId(id: AssetId): string {
  return `${id.namespace}/${id.name}${id.version === undefined ? "" : `@${id.version}`}`;
}

export function assetIdOf(id: AssetId | string): AssetId {
  if (typeof id !== "string") return id;
  const parsed = parseAssetId(id);
  if (!parsed) throw new Error(`非法资产 id: ${id}（应形如 ns/name@version）`);
  return parsed;
}

/** 覆盖集：路径 → 值。同一路径后写覆盖先写（合并语义）。 */
export type OverrideSet = Readonly<Record<string, unknown>>;

type PathSegment = string | number;

export function parseOverridePath(path: string): PathSegment[] {
  const segments: PathSegment[] = [];
  for (const part of path.split(".")) {
    if (part.length === 0) throw new Error(`覆盖路径含空段: ${path}`);
    const match = /^([A-Za-z0-9_-]+)((?:\[\d+\])*)$/.exec(part);
    if (!match) throw new Error(`非法覆盖路径段 "${part}"（路径: ${path}）`);
    segments.push(match[1]!);
    for (const indexMatch of match[2]!.matchAll(/\[(\d+)\]/g)) {
      segments.push(Number(indexMatch[1]));
    }
  }
  return segments;
}

/**
 * 把一份 `OverrideSet` 施加到源值上，返回合成后的新值（不改源值）。
 * 路径上不存在的中间对象会按下一段的类型创建（数字下标建数组，否则建对象）；
 * 已存在的中间对象走结构共享（浅拷贝所在层）。
 */
export function applyOverrideSet<T>(source: T, overrides: OverrideSet): T {
  let root: unknown = source;
  const keys = Object.keys(overrides).sort();
  for (const path of keys) {
    root = setAtPath(root, parseOverridePath(path), overrides[path], path);
  }
  return root as T;
}

function setAtPath(current: unknown, segments: readonly PathSegment[], value: unknown, path: string): unknown {
  if (segments.length === 0) return value;
  const [head, ...rest] = segments as [PathSegment, ...PathSegment[]];
  if (typeof head === "number") {
    const array = Array.isArray(current) ? [...current] : [];
    if (head > array.length) throw new Error(`覆盖路径越界: ${path}`);
    array[head] = rest.length === 0 ? value : setAtPath(array[head], rest, value, path);
    return array;
  }
  const object: Record<string, unknown> =
    current !== null && typeof current === "object" && !Array.isArray(current)
      ? { ...(current as Record<string, unknown>) }
      : {};
  object[head] = rest.length === 0 ? value : setAtPath(object[head], rest, value, path);
  return object;
}

/** 读取覆盖路径上的当前值（不存在返回 undefined；用于诊断「覆盖的键是否存在」）。 */
export function getAtPath(source: unknown, path: string): unknown {
  let cursor: unknown = source;
  for (const segment of parseOverridePath(path)) {
    if (cursor === null || cursor === undefined || typeof cursor !== "object") return undefined;
    if (typeof segment === "number") {
      if (!Array.isArray(cursor)) return undefined;
      cursor = cursor[segment];
    } else {
      if (Array.isArray(cursor)) return undefined;
      cursor = (cursor as Record<string, unknown>)[segment];
    }
  }
  return cursor;
}

/** 合并多个覆盖集：后面的覆盖前面的同名路径。 */
export function mergeOverrideSets(...sets: readonly (OverrideSet | undefined | null)[]): OverrideSet {
  const merged: Record<string, unknown> = {};
  for (const set of sets) {
    if (!set) continue;
    for (const [path, value] of Object.entries(set)) merged[path] = value;
  }
  return merged;
}

/**
 * 资产解析结果：源 + 覆盖集 → 求值输入。
 * 调用方拿到的是纯数据（不含函数），可直接进 IR 节点指纹或节点缓存键。
 */
export interface ResolvedAsset<T = Record<string, unknown>> {
  readonly id: AssetId;
  readonly source: T;
  readonly overrides: OverrideSet;
  readonly value: T;
}

export function resolveAsset<T extends object>(id: AssetId | string, source: T, overrides: OverrideSet = {}): ResolvedAsset<T> {
  const assetId = assetIdOf(id);
  return { id: assetId, source, overrides, value: applyOverrideSet(source, overrides) };
}
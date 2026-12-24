/**
 * 全局 ShaderChunk 补丁托管（单源 · 幂等 · 可观察）。
 *
 * three 的 `THREE.ShaderChunk` 是进程级全局单例：任何宿主部件（太阳软阴影、材质注入等）
 * 直接改写某个 chunk，都会影响此后所有渲染器编译出的程序；而同一部件被多次调用（构造 + 重拟合、
 * 多渲染器共存）时，若只是简单 `replace` / `slice(0, i) + insert`，就会把同一段 GLSL 注入多份，
 * 触发 `redefinition` / `function already has a body` 之类的编译失败——整场材质集体不出画。
 *
 * 本模块把「改全局 chunk」收口为唯一入口：
 * - 每个补丁用 `id` 登记，`locate(source)` 给出补丁在**原始文本与已打补丁文本上都成立**的替换区间；
 * - 先查 `marker` 再定位：已注入过也只做整块替换（刷新内嵌常量），**绝不会二次插入**；
 * - 内容真变化时递增该 chunk 的版本号并广播回执，渲染系统据此把场景内受光材质置脏重编译。
 */
import * as THREE from 'three';

/** 一条全局 ShaderChunk 补丁声明。 */
export interface ShaderChunkPatchSpec {
  /** 补丁条目 id（全局唯一，便于定位与日志）。 */
  readonly id: string;
  /** 目标 chunk 名（`THREE.ShaderChunk` 的键，如 `'shadowmap_pars_fragment'`）。 */
  readonly chunk: string;
  /** 补丁块标记（必须出现在 `build()` 产物里）；用于辨识「该 chunk 已被本补丁覆盖」。 */
  readonly marker: string;
  /**
   * 解析替换区间 `[start, end)`。
   * 同一定位函数必须对「未打补丁的原始 chunk」与「已打补丁的 chunk」都返回覆盖同一逻辑区块的区间，
   * 这样已注入时是用新块整块替换旧块，而不是追加。
   */
  readonly locate: (source: string) => { readonly start: number; readonly end: number } | null;
  /** 生成要写入的 GLSL 块（每次 apply 都重新调用，以刷新内嵌常量）。 */
  readonly build: () => string;
}

/** 一次补丁应用的回执。 */
export interface ShaderChunkPatchReceipt {
  readonly id: string;
  readonly chunk: string;
  /** 本次调用是否真的改动了 chunk 文本。 */
  readonly changed: boolean;
  /** 该 chunk 的累计版本号（内容每次变化 +1；未变化保持原值）。 */
  readonly version: number;
  /** 未应用原因（`locate` 失败 / chunk 缺失）；成功时不出现。 */
  readonly skipped?: 'missing-chunk' | 'anchor-not-found' | 'locate-invalid';
}

type ShaderChunkTable = Record<string, string>;

const versions = new Map<string, number>();
const applied = new Set<string>();
const listeners = new Set<(receipt: ShaderChunkPatchReceipt) => void>();

function chunkTable(): ShaderChunkTable {
  return THREE.ShaderChunk as unknown as ShaderChunkTable;
}

/** 当前某 chunk 的累计补丁版本号（从未变更 = 0）。 */
export function shaderChunkPatchVersion(chunk: string): number {
  return versions.get(chunk) ?? 0;
}

/** 订阅全局 chunk 补丁回执；返回退订函数。渲染系统用它让受光材质在常量刷新后重编译。 */
export function subscribeShaderChunkPatch(listener: (receipt: ShaderChunkPatchReceipt) => void): () => void {
  listeners.add(listener);
  return () => {
    listeners.delete(listener);
  };
}

/**
 * 应用（或刷新）一条全局 ShaderChunk 补丁。
 *
 * 不抛异常：定位失败时返回带 `skipped` 的回执且不触碰 chunk（宁可不注入，也不注入半截 / 注入两份）。
 */
export function applyShaderChunkPatch(spec: ShaderChunkPatchSpec): ShaderChunkPatchReceipt {
  const table = chunkTable();
  const before = table[spec.chunk];
  const versionBefore = shaderChunkPatchVersion(spec.chunk);
  if (typeof before !== 'string') {
    return { id: spec.id, chunk: spec.chunk, changed: false, version: versionBefore, skipped: 'missing-chunk' };
  }

  let span: { readonly start: number; readonly end: number } | null = null;
  try {
    span = spec.locate(before);
  } catch {
    span = null;
  }
  if (!span || !Number.isFinite(span.start) || !Number.isFinite(span.end) || span.start < 0 || span.end <= span.start || span.end > before.length) {
    return { id: spec.id, chunk: spec.chunk, changed: false, version: versionBefore, skipped: 'locate-invalid' };
  }
  // 已注入过时替换区间必须覆盖旧块 marker：否则会在旧块之后残缺叠加（重复常量 / 重复函数）。
  const markerAt = before.indexOf(spec.marker);
  if (markerAt >= 0 && (span.start > markerAt || span.end <= markerAt)) {
    return { id: spec.id, chunk: spec.chunk, changed: false, version: versionBefore, skipped: 'locate-invalid' };
  }

  const glsl = spec.build();
  if (!glsl.includes(spec.marker)) {
    // 补丁块不带 marker 就无法在下次调用时辨认「已注入」，会退化成重复插入——直接拒收。
    return { id: spec.id, chunk: spec.chunk, changed: false, version: versionBefore, skipped: 'anchor-not-found' };
  }
  const next = before.slice(0, span.start) + glsl + before.slice(span.end);

  let changed = false;
  let version = versionBefore;
  if (next !== before) {
    table[spec.chunk] = next;
    changed = true;
    version = versionBefore + 1;
    versions.set(spec.chunk, version);
  }
  applied.add(spec.id);

  const receipt: ShaderChunkPatchReceipt = { id: spec.id, chunk: spec.chunk, changed, version };
  if (changed) {
    for (const listener of [...listeners]) {
      try {
        listener(receipt);
      } catch {
        // 订阅方异常不得破坏补丁写入；渲染系统内部自带 try/catch 兜底。
      }
    }
  }
  return receipt;
}

/** 该补丁 id 是否成功应用过（诊断用）。 */
export function isShaderChunkPatchApplied(id: string): boolean {
  return applied.has(id);
}
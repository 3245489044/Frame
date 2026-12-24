/**
 * 材质增强器栈（基础通用框架 · 表现侧 G1）。
 *
 * 问题背景：three 的 `Material.clone()` 不复制 `onBeforeCompile` / `customProgramCacheKey`
 * （`Material.copy` 只拷参数），任何“增强材质按实例克隆后覆写回调”的写法都会静默剥掉
 * 之前安装的全部 GLSL 层（runtime-plan / appearance / 贴花 …）。
 *
 * 本模块提供唯一的增强入口与克隆入口：
 * - `installMaterialEnhancer(material, enhancer)`：链式安装；同 id 幂等替换；保留并组合
 *   安装前已存在的 `onBeforeCompile` / `customProgramCacheKey`（作为 base，不丢）；
 * - `uninstall()`：移除该增强器并恢复上一份状态（全部移除后精确还原 base 回调与 base 键）；
 * - `cloneMaterialWithEnhancers(source)`：**唯一允许的材质克隆入口**——clone 参数后重装源材质
 *   的完整增强器链（含 base 回调/键），保证克隆与源材质着色等价；
 * - `listMaterialEnhancers(material)` / `collectEnhancerVertexAttributes(material)`：
 *   供几何分块内核读取“材质栈需要哪些顶点属性”的契约来源。
 *
 * 纪律：定义 enhancer 的业务模块不再直接给 `material.onBeforeCompile` / `customProgramCacheKey`
 * 赋值（全仓仅本文件可写）。
 */

import * as THREE from "three";

/** 增强器声明的顶点属性契约（几何层按此透传/补缺省；与 G2 顶点属性协议同构）。 */
export interface EnhancerVertexAttributeSpec {
  readonly name: string;
  readonly itemSize: number;
  /** point：位置量（跟块局部帧平移/旋转）；direction：方向量（只旋转并归一化）；linear：逐顶点线性插值；flat：不插值。 */
  readonly semantic: "point" | "direction" | "linear" | "flat";
  /** 语义缺省值（源几何缺该属性时显式填充；不再让 WebGL 的 (0,0,0,1) 参与语义）。 */
  readonly defaultValue: readonly number[];
  readonly interpolate?: "linear" | "nearest";
}

/** 材质增强器：顺序 apply 到 three 的 shader 参数对象上。 */
export interface MaterialEnhancer {
  /** 幂等键：同 id 重复安装视为原位替换。 */
  readonly id: string;
  /** 进入 program cache key 的代码特征键（不得包含逐实例的可变状态值）。 */
  readonly featureKey: string;
  /** 本增强器着色所需的顶点属性（几何层契约来源）。 */
  readonly attributes?: readonly EnhancerVertexAttributeSpec[];
  apply(shader: THREE.WebGLProgramParametersWithUniforms, renderer?: THREE.WebGLRenderer | null): void;
  dispose?(): void;
}

type CompileFn = THREE.Material["onBeforeCompile"];
type CacheKeyFn = THREE.Material["customProgramCacheKey"];

interface EnhancerStackState {
  baseCompile: CompileFn;
  baseKey: CacheKeyFn;
  readonly enhancers: MaterialEnhancer[];
  readonly handler: CompileFn;
  readonly keyFn: CacheKeyFn;
}

const STATES = new WeakMap<THREE.Material, EnhancerStackState>();

function computeBaseKey(material: THREE.Material, state: EnhancerStackState): string {
  const baseKey = state.baseKey;
  if (typeof baseKey !== "function" || baseKey === THREE.Material.prototype.customProgramCacheKey) return "";
  const value = baseKey.call(material);
  return typeof value === "string" ? value : "";
}

function ensureState(material: THREE.Material): EnhancerStackState {
  const existing = STATES.get(material);
  if (existing !== undefined) return existing;

  // 捕获安装前已存在的增强层（如历史遗留的命令式 onBeforeCompile），作为 base 保留并参与组合。
  const currentCompile = material.onBeforeCompile;
  const currentKey = material.customProgramCacheKey;
  const baseCompile: CompileFn =
    typeof currentCompile === "function" && currentCompile !== THREE.Material.prototype.onBeforeCompile
      ? currentCompile
      : THREE.Material.prototype.onBeforeCompile;
  const baseKey: CacheKeyFn =
    typeof currentKey === "function" && currentKey !== THREE.Material.prototype.customProgramCacheKey
      ? currentKey
      : THREE.Material.prototype.customProgramCacheKey;

  let state: EnhancerStackState;
  const handler: CompileFn = function (this: THREE.Material, shader, renderer) {
    const st = STATES.get(material);
    if (st === undefined) return;
    if (st.baseCompile && st.baseCompile !== THREE.Material.prototype.onBeforeCompile) {
      st.baseCompile.call(material, shader, renderer);
    }
    for (const enhancer of st.enhancers) enhancer.apply(shader, renderer);
  };
  const keyFn: CacheKeyFn = function (this: THREE.Material) {
    const st = STATES.get(material);
    if (st === undefined) return "";
    const base = computeBaseKey(material, st);
    const parts: string[] = [];
    if (base.length > 0) parts.push(base);
    for (const enhancer of st.enhancers) parts.push(enhancer.featureKey);
    return parts.join("|");
  };
  state = { baseCompile, baseKey, enhancers: [], handler, keyFn };
  STATES.set(material, state);
  return state;
}

function syncMaterialHooks(material: THREE.Material, state: EnhancerStackState): void {
  if (state.enhancers.length === 0) {
    // 全部卸载：精确还原安装前的回调与键（与未安装过增强器完全一致）。
    material.onBeforeCompile = state.baseCompile;
    material.customProgramCacheKey = state.baseKey;
  } else {
    material.onBeforeCompile = state.handler;
    material.customProgramCacheKey = state.keyFn;
  }
  material.needsUpdate = true;
}

/**
 * 安装材质增强器（链式、幂等）。
 * 返回卸载函数：只移除本次安装的增强器；全部移除后恢复安装前的 onBeforeCompile / customProgramCacheKey。
 */
export function installMaterialEnhancer(material: THREE.Material, enhancer: MaterialEnhancer): () => void {
  const state = ensureState(material);
  const index = state.enhancers.findIndex((item) => item.id === enhancer.id);
  if (index >= 0) {
    const prev = state.enhancers[index]!;
    if (prev !== enhancer) prev.dispose?.();
    state.enhancers[index] = enhancer;
  } else {
    state.enhancers.push(enhancer);
  }
  syncMaterialHooks(material, state);

  let disposed = false;
  return () => {
    if (disposed) return;
    disposed = true;
    const current = STATES.get(material);
    if (current === undefined) return;
    const at = current.enhancers.indexOf(enhancer);
    if (at < 0) return;
    current.enhancers.splice(at, 1);
    enhancer.dispose?.();
    if (current.enhancers.length === 0) {
      STATES.delete(material);
      material.onBeforeCompile = current.baseCompile;
      material.customProgramCacheKey = current.baseKey;
      material.needsUpdate = true;
      return;
    }
    syncMaterialHooks(material, current);
  };
}

/** 当前已安装的增强器（按 apply 顺序；返回副本）。 */
export function listMaterialEnhancers(material: THREE.Material): readonly MaterialEnhancer[] {
  const state = STATES.get(material);
  return state === undefined ? [] : [...state.enhancers];
}

/** 汇总该材质增强器链上声明的全部顶点属性契约（按 name 去重，先声明优先）。 */
export function collectEnhancerVertexAttributes(material: THREE.Material): readonly EnhancerVertexAttributeSpec[] {
  const state = STATES.get(material);
  if (state === undefined) return [];
  const seen = new Set<string>();
  const result: EnhancerVertexAttributeSpec[] = [];
  for (const enhancer of state.enhancers) {
    if (!enhancer.attributes) continue;
    for (const spec of enhancer.attributes) {
      if (seen.has(spec.name)) continue;
      seen.add(spec.name);
      result.push(spec);
    }
  }
  return result;
}

/**
 * 唯一允许的材质克隆入口：克隆参数后重装源材质的完整增强器链。
 * 注意：携带逐实例可变状态的增强器（如按块裁剪 uniform）由调用方在克隆后自行安装；
 * 本函数重装的是源材质已有的“共享特征层”（runtime-plan / appearance 等）。
 */
export function cloneMaterialWithEnhancers<T extends THREE.Material>(source: T): T {
  const clone = source.clone() as T;
  const state = STATES.get(source);
  if (state === undefined || state.enhancers.length === 0) return clone;
  if (state.baseCompile && state.baseCompile !== THREE.Material.prototype.onBeforeCompile) {
    clone.onBeforeCompile = state.baseCompile;
    clone.customProgramCacheKey = state.baseKey;
  }
  for (const enhancer of state.enhancers) installMaterialEnhancer(clone, enhancer);
  return clone;
}
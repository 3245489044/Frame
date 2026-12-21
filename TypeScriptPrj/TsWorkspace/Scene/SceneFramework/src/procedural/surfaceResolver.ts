/**
 * 表面解析统一出口 —— 引擎无关纯计算。
 *
 * 配方侧两种形态走同一个出口：
 * - `preset`：旧预设工厂闭包（兼容存量配方）；
 * - `layers`：声明式图层树（新材质首选）。
 *
 * 解析结果统一为 `SurfaceFn`；不在这里做缓存、烘焙或渲染对象构造。
 */

import { SURFACE_PRESETS } from "./presets/index.js";
import { resolveLayerSurface, type SurfaceLayersDecl } from "./layerGraph.js";
import { resolveGenericMaterial, type GenericMaterialDecl } from "./genericMaterial.js";
import { resolveMaterialGraph, type MaterialGraphDecl } from "./graph/index.js";
import type { SurfaceFn } from "./presets/types.js";

/** 表面解析声明：与配方 `SurfaceDecl` 对齐。 */
export interface SurfaceResolveDecl {
  readonly mode?: "preset" | "layers" | "generic" | "graph";
  readonly preset?: string;
  readonly params?: Readonly<Record<string, unknown>>;
  readonly layers?: SurfaceLayersDecl;
  /** 通用材质描述符：所有模型共用一份求值逻辑，差异只改参数。 */
  readonly generic?: GenericMaterialDecl;
  /** 材质图（material-graph/v1 扁平图）：P1 起的统一求值形态。 */
  readonly graph?: MaterialGraphDecl;
}

/** 解析错误码（门禁层按 code 归类）。 */
export type SurfaceResolveCode =
  | "surface/preset-unknown"
  | "surface/layers-empty"
  | "surface/generic-empty"
  | "surface/graph-empty"
  | "surface/graph-invalid"
  | "surface/decl-missing";

/** 解析结果：成功给 `fn`，失败给稳定错误码。 */
export interface SurfaceResolveResult {
  readonly ok: boolean;
  readonly fn?: SurfaceFn;
  readonly code?: SurfaceResolveCode;
  readonly message?: string;
}

/** 按声明解析表面采样函数；未注册预设不静默兜底成常数表面。 */
export function resolveSurface(decl: SurfaceResolveDecl | undefined): SurfaceResolveResult {
  if (!decl) return { ok: false, code: "surface/decl-missing", message: "表面声明为空" };

  const mode = decl.mode ?? (decl.generic ? "generic" : decl.graph ? "graph" : decl.layers ? "layers" : "preset");

  if (mode === "graph") {
    if (!decl.graph) {
      return { ok: false, code: "surface/graph-empty", message: "材质图声明为空" };
    }
    const resolved = resolveMaterialGraph(decl.graph);
    if (!resolved.ok || !resolved.fn) {
      return { ok: false, code: "surface/graph-invalid", message: resolved.issues.join("; ") };
    }
    return { ok: true, fn: resolved.fn };
  }

  if (mode === "generic") {
    if (!decl.generic) {
      return { ok: false, code: "surface/generic-empty", message: "通用材质描述符为空" };
    }
    return { ok: true, fn: resolveGenericMaterial(decl.generic) };
  }

  if (mode === "layers") {
    if (!decl.layers || decl.layers.layers.length === 0) {
      return { ok: false, code: "surface/layers-empty", message: "图层树为空" };
    }
    return { ok: true, fn: resolveLayerSurface(decl.layers) };
  }

  const presetName = decl.preset ?? "concrete";
  const factory = SURFACE_PRESETS[presetName];
  if (!factory) {
    return {
      ok: false,
      code: "surface/preset-unknown",
      message: `未知表面预设 "${presetName}"`,
    };
  }
  return { ok: true, fn: factory(decl.params ?? {}) };
}

/** 便捷取值：失败时由调用方抛门禁错误；解析出口不直接依赖 SceneBake 错误类型。 */
export function requireSurface(decl: SurfaceResolveDecl | undefined): SurfaceFn {
  const result = resolveSurface(decl);
  if (!result.ok || !result.fn) {
    throw new Error(`${result.code ?? "surface/resolve-failed"}: ${result.message ?? "表面解析失败"}`);
  }
  return result.fn;
}

/**
 * 运行时子集材质模板注册表（P2-2 · 声明式材质第三档：烘焙贴图之外的 GLSL 片段）。
 *
 * 口径：
 * - 输入是 decl-material `buildRuntimePlan(spec)` 产出的 JSON（runtime-plan/v1）：只含位置相关层的
 *   GLSL 片段 + uniform 声明表 + 特征键；本文件不做任何材质语义判断，只负责把片段按锚点注入 three 材质；
 * - 锚点：顶点 `#include <begin_vertex>` 之后写 `vRtWorldPos` / `vRtGeom`；
 *   片元 `#include <metalnessmap_fragment>` 之后（此时 diffuseColor / roughnessFactor / metalnessFactor 均已存在）；
 * - 变体缓存：`material.customProgramCacheKey = () => featureKey|geomFlag`，同特征键的材质共用同一 three 程序；
 * - 几何输入协议：顶点属性 `_RT_GEOM = vec4(valid, edgeDistMeters, recess01, 0)`；
 *   未写该属性的旧网格 attribute 缺省全 0 → valid=0 → 运行时权重恒 0（显式中性降级，不静默变"满墙积灰"）。
 */

import * as THREE from "three";
import { installMaterialEnhancer } from "./materialEnhancer.js";

export interface RuntimeUniformDecl {
  readonly name: string;
  readonly type: "float" | "vec3";
  readonly value: number | readonly number[];
  readonly layer?: string;
  readonly macro?: string;
  readonly param?: string;
}

export interface RuntimePlanGlsl {
  readonly vertexHead: string;
  readonly vertexBody: string;
  readonly fragmentHead: string;
  readonly fragmentBody: string;
}

export interface RuntimePlan {
  readonly schema: string;
  readonly featureKey: string;
  readonly layers: ReadonlyArray<{ readonly id: string; readonly op: string; readonly by: string; readonly edits: readonly string[]; readonly prefix: string; readonly signal: string }>;
  readonly macro?: { readonly id: string; readonly op: string; readonly by: string; readonly edits: readonly string[]; readonly prefix: string; readonly signal: string } | null;
  readonly uniforms: readonly RuntimeUniformDecl[];
  readonly glsl: RuntimePlanGlsl;
  readonly cost: {
    readonly layers: number;
    readonly noiseSamples: number;
    readonly macroNoiseSamples?: number;
    readonly uniforms: number;
    readonly gated?: { readonly layers: number; readonly noiseSamplesGuarded: number };
  };
}

export interface AttachRuntimeResult {
  readonly attached: boolean;
  readonly featureKey: string;
  readonly cacheKey: string;
  readonly warnings: readonly string[];
}

const VERTEX_ANCHOR = "#include <begin_vertex>";
const FRAGMENT_ANCHOR = "#include <metalnessmap_fragment>";

/** 变体登记：cacheKey → 挂载次数（同键共用一份 three 程序，统计"贴材质数 / 变体数"）。 */
const variantAttachments = new Map<string, number>();

function injectAfter(source: string, anchor: string, body: string): string | null {
  const idx = source.indexOf(anchor);
  if (idx < 0) return null;
  const end = idx + anchor.length;
  return `${source.slice(0, end)}\n${body}\n${source.slice(end)}`;
}

/**
 * 把 runtime-plan/v1 挂载到 three 材质上（幂等：重复挂载覆盖同一特征键的补丁）。
 * plan 为空 / 无片段 → 返回 attached=false，材质保持原样（烘焙档单用）。
 */
export function attachMaterialRuntime(
  material: THREE.Material,
  plan: RuntimePlan | null | undefined,
  options: { hasGeometryAttrs?: boolean } = {},
): AttachRuntimeResult {
  const empty: AttachRuntimeResult = {
    attached: false,
    featureKey: plan?.featureKey ?? "",
    cacheKey: "",
    warnings: [],
  };
  if (!material || !plan || !plan.glsl || !plan.glsl.fragmentBody) return empty;

  const warnings: string[] = [];
  const geomFlag = options.hasGeometryAttrs === true ? "1" : "0";
  const cacheKey = `${plan.featureKey}|g${geomFlag}`;

  // G1：运行时层作为材质增强器安装（链式组合；不再直接覆写 onBeforeCompile/customProgramCacheKey）。
  installMaterialEnhancer(material, {
    id: "runtime-plan",
    featureKey: cacheKey,
    attributes: [
      { name: "_RT_GEOM", itemSize: 4, semantic: "linear", defaultValue: [0, 0, 0, 0], interpolate: "linear" },
    ],
    apply: (shader: THREE.WebGLProgramParametersWithUniforms): void => {
      const g = plan.glsl;
      const vertexOut = injectAfter(shader.vertexShader, VERTEX_ANCHOR, g.vertexBody);
      if (vertexOut === null) {
        warnings.push(`runtime: vertex 锚点 ${VERTEX_ANCHOR} 缺失，运行时顶点注入跳过（featureKey=${plan.featureKey}）`);
      } else {
        // vertexHead 声明（attribute/varying）放到 shader 顶部（#version 之后由 three 自动处理，直接前置）
        shader.vertexShader = `${g.vertexHead}\n${vertexOut}`;
      }
      const fragmentOut = injectAfter(shader.fragmentShader, FRAGMENT_ANCHOR, g.fragmentBody);
      if (fragmentOut === null) {
        warnings.push(`runtime: fragment 锚点 ${FRAGMENT_ANCHOR} 缺失，运行时片元注入跳过（featureKey=${plan.featureKey}）`);
      } else {
        shader.fragmentShader = `${g.fragmentHead}\n${fragmentOut}`;
      }
      for (const u of plan.uniforms) {
        const value =
          u.type === "vec3"
            ? new THREE.Vector3(
                Number((u.value as readonly number[])[0] ?? 0),
                Number((u.value as readonly number[])[1] ?? 0),
                Number((u.value as readonly number[])[2] ?? 0),
              )
            : Number(u.value ?? 0);
        shader.uniforms[u.name] = { value };
      }
    },
  });
  variantAttachments.set(cacheKey, (variantAttachments.get(cacheKey) ?? 0) + 1);

  // attach 时立即在两条空锚点探针上跑一次，锚点缺失在挂载期就显式告警（不等 WebGL 编译）。
  const probe = {
    vertexShader: `void main() {\n${VERTEX_ANCHOR}\n}`,
    fragmentShader: `void main() {\n${FRAGMENT_ANCHOR}\n}`,
    uniforms: {} as Record<string, THREE.IUniform>,
  } as unknown as THREE.WebGLProgramParametersWithUniforms;
  material.onBeforeCompile(probe, null as unknown as THREE.WebGLRenderer);

  return { attached: true, featureKey: plan.featureKey, cacheKey, warnings };
}

/** 诊断：运行时模板变体统计（同 cacheKey 多材质共用一份程序）。 */
export function runtimeMaterialStats(): { variants: number; attachments: number; keys: string[] } {
  let attachments = 0;
  for (const n of variantAttachments.values()) attachments += n;
  return { variants: variantAttachments.size, attachments, keys: [...variantAttachments.keys()].sort() };
}

/** 测试用：清空变体登记。 */
export function resetRuntimeMaterialStats(): void {
  variantAttachments.clear();
}
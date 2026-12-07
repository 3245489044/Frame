import type * as THREE from 'three';

/** 一个注入点：在 three 的某个 chunk 锚点之后插入一段 GLSL。 */
export interface PatchChunk {
  /** three 的 chunk 锚点原文，例如 `#include <map_fragment>`。 */
  anchor: string;
  /** 插到锚点之后的 GLSL（不含换行，插入时自动补一处）。 */
  insert: string;
}

/**
 * 声明式的着色器补丁。锚点与片段都由调用方给出，
 * 本模块只负责按顺序替换并维护程序缓存键，不认识任何业务语义。
 */
export interface ShaderPatch {
  uniforms?: Record<string, THREE.IUniform>;
  vertex?: PatchChunk[];
  fragment?: PatchChunk[];
  /** 自定义缓存键成分；不填时按键由全部片段内容派生。 */
  cacheKey?: string;
}

function applyChunks(source: string, chunks: PatchChunk[]): string {
  return chunks.reduce((acc, chunk) => acc.replace(chunk.anchor, `${chunk.anchor}\n${chunk.insert}`), source);
}

function keyOf(patch: ShaderPatch): string {
  if (patch.cacheKey) return patch.cacheKey;
  const parts = [...(patch.vertex ?? []), ...(patch.fragment ?? [])].map((c) => c.anchor + c.insert);
  return parts.join('\u0001');
}

/**
 * 给 MeshStandardMaterial 挂上声明式补丁。
 *
 * 同一材质再次调用会整体替换（`onBeforeCompile` 只能有一个实现），
 * 多段内容请合并成一次 patch 传进来。
 */
export function applyShaderPatch(material: THREE.MeshStandardMaterial, patch: ShaderPatch): void {
  const uniforms = patch.uniforms ?? {};
  const vertex = patch.vertex ?? [];
  const fragment = patch.fragment ?? [];
  material.onBeforeCompile = (shader) => {
    Object.assign(shader.uniforms, uniforms);
    shader.vertexShader = applyChunks(shader.vertexShader, vertex);
    shader.fragmentShader = applyChunks(shader.fragmentShader, fragment);
  };
  material.customProgramCacheKey = () => keyOf(patch);
}

/** 世界坐标注入的内容（全部为调用方 GLSL）。 */
export interface WorldSpaceInjection {
  /** 世界坐标 varying 的名字，默认 vWorldPos。产品若已有既定命名可覆盖。 */
  varyingName?: string;
  uniforms?: Record<string, THREE.IUniform>;
  /** 追加到片元 <common> 之后（通常放自定义函数与前缀宏）。 */
  fragmentHead?: string;
  /** <map_fragment> 之后：改 diffuseColor / alpha。 */
  body?: string;
  /** <normal_fragment_maps> 之后：改 normal。 */
  normalBody?: string;
  /** <opaque_fragment> 之后：改最终出射光。 */
  lightingBody?: string;
  /** 额外的缓存键成分（同一材质按参数区分程序时用）。 */
  cacheKey?: string;
}

/**
 * 世界坐标 varying + 按 chunk 锚点的自定义 GLSL。
 *
 * 顶点侧在 <begin_vertex> 处写入世界坐标（实例化网格走 instanceMatrix，
 * 否则走 modelMatrix），片元侧按锚点插入调用方内容。
 * 本质是 `applyShaderPatch` 的一个常用组合：锚点固定、内容可变。
 */
export function injectWorldSpace(
  material: THREE.MeshStandardMaterial,
  injection: WorldSpaceInjection,
): void {
  const varying = injection.varyingName ?? 'vWorldPos';
  const fragment: PatchChunk[] = [
    { anchor: '#include <common>', insert: `varying vec3 ${varying};\n${injection.fragmentHead ?? ''}` },
    { anchor: '#include <map_fragment>', insert: injection.body ?? '' },
  ];
  if (injection.normalBody) {
    fragment.push({ anchor: '#include <normal_fragment_maps>', insert: injection.normalBody });
  }
  if (injection.lightingBody) {
    fragment.push({ anchor: '#include <opaque_fragment>', insert: injection.lightingBody });
  }

  const patch: ShaderPatch = {
    uniforms: injection.uniforms,
    vertex: [
      { anchor: '#include <common>', insert: `varying vec3 ${varying};` },
      {
        anchor: '#include <begin_vertex>',
        insert: `#ifdef USE_INSTANCING
  ${varying} = (modelMatrix * instanceMatrix * vec4(transformed, 1.0)).xyz;
#else
  ${varying} = (modelMatrix * vec4(transformed, 1.0)).xyz;
#endif`,
      },
    ],
    fragment,
  };
  if (injection.cacheKey) patch.cacheKey = injection.cacheKey;
  applyShaderPatch(material, patch);
}

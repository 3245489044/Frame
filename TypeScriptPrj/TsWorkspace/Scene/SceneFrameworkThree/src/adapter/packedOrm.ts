/**
 * PackedOrm 单次采样增强器（B3 · 逐像素等价）。
 *
 * 问题背景：decl-material 烘焙的 ORM 贴图按 R=AO / G=roughness / B=metalness 打包；
 * 声明材质把同一张贴图同时挂到 `roughnessMap / metalnessMap / aoMap` 三槽，three 的标准
 * 片元会在 `roughnessmap_fragment`、`metalnessmap_fragment`、`aomap_fragment` 各采一次
 * （每像素 3 次同纹理同 UV 的采样 → 带宽与 TMU 各 ×3）。
 *
 * 本增强器在满足前提（三槽指向同一非空贴图实例）时，把三次采样折叠为一次：
 * - 在 roughness 段采样一次得 `vec4 slPackedOrm`，`roughnessFactor *= slPackedOrm.g`；
 * - metalness 段改读 `slPackedOrm.b`；
 * - AO 段把 `texture2D( aoMap, vAoMapUv ).r` 换成 `slPackedOrm.r`（其余 AO 逻辑原样保留）。
 *
 * 等价性：三槽是同一 Texture 实例 → UV 变换 / channel / 过滤完全一致，单次采样结果与三次逐一相等，
 * 后续算术表达式逐字未改 → 逐像素等价。
 *
 * 兼容性：
 * - 通过 G1 增强器栈安装（必须在 `runtime-plan` 与 `appearance` 之后安装，原因见下）；
 * - `runtime-plan` 在 `#include <metalnessmap_fragment>` 之后注入片段：本增强器只替换该 include
 *   标签本身，注入体仍紧跟在 metalness 段之后，`roughnessFactor / metalnessFactor / diffuseColor` 可见；
 * - `appearance` 的 stochastic 模式会把 rough/metal/ao 的 `#include` 展开为带 `apStUv(...)` 的
 *   chunk 文本：本增强器同时兼容「include 标签未展开」与「已展开」两种形态，按采样表达式改写，
 *   并把 rough 段的实际 UV（含 apStUv 包裹）作为唯一采样点。
 */

import * as THREE from "three";
import { installMaterialEnhancer } from "./materialEnhancer.js";

export const PACKED_ORM_ENHANCER_ID = "packed-orm";
export const PACKED_ORM_FEATURE_KEY = "orm1";
export const PACKED_ORM_SHADER_VERSION = "orm-v1";

/** 三槽前提：roughnessMap / metalnessMap / aoMap 指向同一非空 Texture 实例。 */
export function packedOrmEligible(material: THREE.Material | null | undefined): boolean {
  if (!material) return false;
  const std = material as THREE.MeshStandardMaterial;
  const orm = std.roughnessMap ?? null;
  return orm !== null && orm === std.metalnessMap && orm === std.aoMap;
}

const ROUGH_DECL = "float roughnessFactor = roughness;";
const ROUGH_SAMPLE_PLAIN = "vec4 texelRoughness = texture2D( roughnessMap, vRoughnessMapUv );";
const METAL_SAMPLE_PLAIN = "vec4 texelMetalness = texture2D( metalnessMap, vMetalnessMapUv );";
const AO_SAMPLE_PLAIN = "texture2D( aoMap, vAoMapUv ).r";
// 允许一层嵌套括号（apStUv( vRoughnessMapUv )）的采样表达式。
const ROUGH_SAMPLE_RE = /vec4 texelRoughness = texture2D\(\s*roughnessMap,\s*((?:[^()]|\([^()]*\))*)\);/;
const METAL_SAMPLE_RE = /vec4 texelMetalness = texture2D\(\s*metalnessMap,\s*((?:[^()]|\([^()]*\))*)\);/;
const AO_SAMPLE_RE = /texture2D\(\s*aoMap,\s*(?:[^()]|\([^()]*\))*\s*\)\.r/g;
const AO_SAMPLE_TEST = /texture2D\(\s*aoMap,\s*(?:[^()]|\([^()]*\))*\s*\)\.r/;

function chunkOf(name: string): string {
  const chunk = (THREE.ShaderChunk as unknown as Record<string, string>)[name];
  return typeof chunk === "string" ? chunk : "";
}

/**
 * 改写片元源码：把三段 ORM 采样折叠为一次。返回 { source, patched }；前提模式不匹配时不改动源码。
 * 导出供单测直接断言生成文本（不依赖 WebGL 上下文）。
 */
export function patchPackedOrmFragment(source: string): { source: string; patched: boolean } {
  let out = source;

  // 1) roughness：唯一采样点 + slPackedOrm 声明（块外可见，供 metalness / AO 复用）。
  if (out.includes("#include <roughnessmap_fragment>")) {
    const chunk = chunkOf("roughnessmap_fragment");
    if (!chunk.includes(ROUGH_SAMPLE_PLAIN)) return { source, patched: false };
    const replaced = chunk
      .replace(ROUGH_DECL, `${ROUGH_DECL}\nvec4 slPackedOrm = vec4( 1.0 );`)
      .replace(ROUGH_SAMPLE_PLAIN, "slPackedOrm = texture2D( roughnessMap, vRoughnessMapUv );\n\tvec4 texelRoughness = slPackedOrm;");
    out = out.replace("#include <roughnessmap_fragment>", replaced);
  } else {
    if (!ROUGH_SAMPLE_RE.test(out)) return { source, patched: false };
    if (!out.includes(ROUGH_DECL)) return { source, patched: false };
    out = out.replace(ROUGH_DECL, `${ROUGH_DECL}\nvec4 slPackedOrm = vec4( 1.0 );`);
    out = out.replace(
      ROUGH_SAMPLE_RE,
      (_m, uv: string) => `slPackedOrm = texture2D( roughnessMap, ${uv.trim()} );\n\tvec4 texelRoughness = slPackedOrm;`,
    );
  }

  // 2) metalness：复用 slPackedOrm.b（#ifdef USE_METALNESSMAP 结构原样保留）。
  if (out.includes("#include <metalnessmap_fragment>")) {
    const chunk = chunkOf("metalnessmap_fragment");
    if (!chunk.includes(METAL_SAMPLE_PLAIN)) return { source, patched: false };
    out = out.replace("#include <metalnessmap_fragment>", chunk.replace(METAL_SAMPLE_PLAIN, "vec4 texelMetalness = slPackedOrm;"));
  } else if (METAL_SAMPLE_RE.test(out)) {
    out = out.replace(METAL_SAMPLE_RE, "vec4 texelMetalness = slPackedOrm;");
  } else {
    return { source, patched: false };
  }

  // 3) AO：只换采样值 .r，其余 AO 逻辑（intensity / clearcoat / sheen / specular occlusion）原样保留。
  if (out.includes("#include <aomap_fragment>")) {
    const chunk = chunkOf("aomap_fragment");
    if (!chunk.includes(AO_SAMPLE_PLAIN)) return { source, patched: false };
    out = out.replace("#include <aomap_fragment>", chunk.split(AO_SAMPLE_PLAIN).join("slPackedOrm.r"));
  } else if (AO_SAMPLE_TEST.test(out)) {
    out = out.replace(AO_SAMPLE_RE, "slPackedOrm.r");
  } else {
    return { source, patched: false };
  }
  return { source: out, patched: true };
}

/**
 * 给满足前提的材质安装 PackedOrm 增强器（幂等；不满足前提时返回空卸载函数且不进入增强器栈）。
 * 必须在 `attachMaterialRuntime` 与 `installAppearanceShader` 之后调用（见文件头兼容性说明）。
 */
export function installPackedOrm(material: THREE.Material): () => void {
  if (!packedOrmEligible(material)) return () => {};
  return installMaterialEnhancer(material, {
    id: PACKED_ORM_ENHANCER_ID,
    featureKey: PACKED_ORM_FEATURE_KEY,
    apply: (shader: THREE.WebGLProgramParametersWithUniforms): void => {
      const result = patchPackedOrmFragment(shader.fragmentShader);
      if (result.patched) shader.fragmentShader = result.source;
    },
  });
}
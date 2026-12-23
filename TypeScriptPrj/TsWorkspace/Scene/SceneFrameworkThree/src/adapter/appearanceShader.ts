/**
 * 外观随机着色层（appearance-v1）：消费逐顶点属性 `_SVAR = (phaseU, phaseV, variant + flip*0.5, tone)`
 * 与世界空间宏观噪声（macro variation），在不增加贴图采样次数的前提下打断贴图的周期复读。
 *
 * 与 triplanar / grain / mask 的关系：
 * - 独立叠加层，`<common>` 注入声明，不改 `<map_fragment>` 主体；triplanar / grain 的静态 GLSL 片段里
 *   预埋了 `#ifdef AP_VARIATION` 调用 `apApplyUv(...)`，只有本层安装时才定义宏 → 未声明 variation
 *   的材质编译结果逐条不变；
 * - UV 路径（mode=uv / declSurface）在 `<uv_vertex>` 后统一把 vMapUv / vNormalMapUv / vRoughnessMapUv /
 *   vMetalnessMapUv / vAoMapUv 加同一相位（five 通道一致，避免法线/ORM 错位）；
 * - 翻转：U 翻转 = 镜像，切线空间法线 x 必须在 TBN 变换前取反（UV 路径展开 normal_fragment_maps 打补丁；
 *   投影路径把 T 取反并交给同一 `apApplyUv`）。
 *
 * 缺省 attribute `_SVAR` = (0,0,0,0)：相位 0、不翻转、tone 解码为 0（中性），不会把未写属性的旧网格拉暗。
 */
import * as THREE from "three";

export interface AppearanceVariationSpec {
  /** 相位抖动上限（tile 单位，0..1）。 */
  readonly phaseJitter?: number;
  /** 是否允许逐件 U 翻转。 */
  readonly flip?: boolean;
  /** 纹理变体层数（P3 前只用层 0）。 */
  readonly variants?: number;
  /** 逐件明度微扰 ±（0..0.2）。 */
  readonly toneJitter?: number;
  /** 逐件粗糙度微扰 ±（0..0.2）。 */
  readonly roughJitter?: number;
}

export interface AppearanceMacroSpec {
  readonly source?: "worldNoise";
  /** 宏观波长（米）。 */
  readonly meters?: number;
  /** 明度/色偏振幅（0..0.6）。 */
  readonly strength?: number;
  readonly tint?: readonly [number, number, number];
  /** 粗糙度振幅（0..0.3）。 */
  readonly roughness?: number;
}

export interface AppearanceInstallOptions {
  readonly variation?: AppearanceVariationSpec;
  readonly macro?: AppearanceMacroSpec;
}

const APPEARANCE_CACHE_PREFIX = "ap-v1";

/** 共享随机/噪声/UV 片段（顶点与片元都注入；只有被用到的函数会进最终程序）。 */
const APPEARANCE_COMMON_GLSL = /* glsl */ `
float apHash13(vec3 p) {
  p = fract(p * 0.1031);
  p += dot(p, p.yzx + 33.33);
  return fract((p.x + p.y) * p.z);
}
float apNoise3(vec3 p) {
  vec3 i = floor(p);
  vec3 f = fract(p);
  f = f * f * (3.0 - 2.0 * f);
  float n000 = apHash13(i);
  float n100 = apHash13(i + vec3(1.0, 0.0, 0.0));
  float n010 = apHash13(i + vec3(0.0, 1.0, 0.0));
  float n110 = apHash13(i + vec3(1.0, 1.0, 0.0));
  float n001 = apHash13(i + vec3(0.0, 0.0, 1.0));
  float n101 = apHash13(i + vec3(1.0, 0.0, 1.0));
  float n011 = apHash13(i + vec3(0.0, 1.0, 1.0));
  float n111 = apHash13(i + vec3(1.0, 1.0, 1.0));
  float x00 = mix(n000, n100, f.x);
  float x10 = mix(n010, n110, f.x);
  float x01 = mix(n001, n101, f.x);
  float x11 = mix(n011, n111, f.x);
  return mix(mix(x00, x10, f.y), mix(x01, x11, f.y), f.z);
}
// 2 octave 值噪声：成本 2 次 3D 噪声，足够做 8–15m 级低频外观变化。
float apFbm2(vec3 p) {
  return 0.65 * apNoise3(p) + 0.35 * apNoise3(p * 2.03 + vec3(5.2, 1.3, 9.7));
}
`;

const APPEARANCE_VERTEX_DECLS = /* glsl */ `
#ifdef AP_VARIATION
attribute vec4 _SVAR;
uniform float uApVertFlip;
varying vec4 vSVar;
#endif
#ifdef AP_MACRO
varying vec3 vApWorldPos;
#endif
`;

const APPEARANCE_FRAGMENT_DECLS = /* glsl */ `
#ifdef AP_VARIATION
varying vec4 vSVar;
uniform float uApFlip;
uniform float uApTone;
uniform float uApRough;
vec2 apApplyUv(vec2 uv, vec4 sv, float allowFlip, inout vec3 T) {
  if (allowFlip * step(0.25, fract(sv.z)) > 0.5) {
    uv.x = -uv.x;
    T = -T;
  }
  return uv + sv.xy;
}
#endif
#ifdef AP_MACRO
varying vec3 vApWorldPos;
uniform float uApMacroInv;
uniform float uApMacroStrength;
uniform vec3 uApMacroTint;
uniform float uApMacroRough;
#endif
`;

const APPEARANCE_VERTEX_UV_BODY = /* glsl */ `
#ifdef AP_VARIATION
vSVar = _SVAR;
float apFlipMask = step(0.25, fract(vSVar.z)) * uApVertFlip;
#ifdef USE_MAP
vMapUv = vec2(mix(vMapUv.x, -vMapUv.x, apFlipMask), vMapUv.y) + vSVar.xy;
#endif
#ifdef USE_AOMAP
vAoMapUv = vec2(mix(vAoMapUv.x, -vAoMapUv.x, apFlipMask), vAoMapUv.y) + vSVar.xy;
#endif
#ifdef USE_NORMALMAP
vNormalMapUv = vec2(mix(vNormalMapUv.x, -vNormalMapUv.x, apFlipMask), vNormalMapUv.y) + vSVar.xy;
#endif
#ifdef USE_METALNESSMAP
vMetalnessMapUv = vec2(mix(vMetalnessMapUv.x, -vMetalnessMapUv.x, apFlipMask), vMetalnessMapUv.y) + vSVar.xy;
#endif
#ifdef USE_ROUGHNESSMAP
vRoughnessMapUv = vec2(mix(vRoughnessMapUv.x, -vRoughnessMapUv.x, apFlipMask), vRoughnessMapUv.y) + vSVar.xy;
#endif
#endif
`;

const APPEARANCE_VERTEX_MACRO_BODY = /* glsl */ `
#ifdef AP_MACRO
vec4 apWorld = vec4(transformed, 1.0);
#ifdef USE_INSTANCING
apWorld = instanceMatrix * apWorld;
#endif
vApWorldPos = (modelMatrix * apWorld).xyz;
#endif
`;

const APPEARANCE_FRAGMENT_BODY = /* glsl */ `
#ifdef AP_VARIATION
{
  // w=0（未写属性的缺省）或 w=1（WebGL 未绑定 attribute 的缺省 (0,0,0,1)）都按中性处理；
  // 编码端 tone∈[0,1) 取不到 1，因此不会误吞有效值。
  float apToneW = (vSVar.w > 1e-5 && vSVar.w < 0.99999) ? (vSVar.w - 0.5) * 2.0 : 0.0;
  diffuseColor.rgb *= 1.0 + apToneW * uApTone;
  roughnessFactor = clamp(roughnessFactor * (1.0 + apToneW * uApRough), 0.02, 1.0);
}
#endif
#ifdef AP_MACRO
{
  float apMacroN = apFbm2(vApWorldPos * uApMacroInv + vec3(13.7, 7.3, 3.1));
  float apMacroW = (apMacroN - 0.5) * 2.0;
  float apTintW = clamp(apMacroW * uApMacroStrength, -1.0, 1.0);
  diffuseColor.rgb *= mix(vec3(1.0), uApMacroTint, apTintW);
  roughnessFactor = clamp(roughnessFactor * (1.0 + apMacroW * uApMacroRough), 0.02, 1.0);
}
#endif
`;

const NORMAL_MAP_LINE = "vec3 mapN = texture2D( normalMap, vNormalMapUv ).xyz * 2.0 - 1.0;";

const NORMAL_FLIP_PATCH = `${NORMAL_MAP_LINE}
#ifdef AP_VARIATION
	if ( step( 0.25, fract( vSVar.z ) ) * uApFlip > 0.5 ) mapN.x = -mapN.x;
#endif`;

function patchNormalFlip(source: string): string {
  const chunk = THREE.ShaderChunk.normal_fragment_maps;
  if (!chunk || !chunk.includes(NORMAL_MAP_LINE)) return source;
  const patched = chunk.replace(NORMAL_MAP_LINE, NORMAL_FLIP_PATCH);
  return source.replace("#include <normal_fragment_maps>", patched);
}

function clamp01(value: number): number {
  return Math.min(1, Math.max(0, Number.isFinite(value) ? value : 0));
}

/**
 * 把外观随机层装到 MeshStandardMaterial 上（组合已有 onBeforeCompile 与 customProgramCacheKey）。
 * 返回卸载函数：恢复上一份 onBeforeCompile / customProgramCacheKey。
 */
export function installAppearanceShader(
  material: THREE.MeshStandardMaterial,
  options: AppearanceInstallOptions = {},
): () => void {
  const variation = options.variation ?? null;
  const macro = options.macro && (options.macro.strength ?? 0.1) > 0 ? options.macro : null;
  if (!variation && !macro) return () => {};

  const previousCompile = material.onBeforeCompile;
  const previousKey = material.customProgramCacheKey;

  const phaseJitter = clamp01(variation?.phaseJitter ?? 0.5);
  const allowFlip = variation?.flip === true ? 1 : 0;
  // 相位由顶点属性带幅度，这里约定：phaseJitter 在属性写入端生效；uniform 只保留翻转/色调/粗糙度。
  void phaseJitter;
  const tone = Math.min(0.2, Math.max(0, variation?.toneJitter ?? 0.04));
  const rough = Math.min(0.2, Math.max(0, variation?.roughJitter ?? 0.03));
  const meters = macro ? Math.max(0.01, macro.meters ?? 8) : 1;
  const strength = macro ? Math.min(0.6, Math.max(0, macro.strength ?? 0.1)) : 0;
  const tint = macro?.tint ?? [1, 1, 1];
  const macroRough = macro ? Math.min(0.3, Math.max(0, macro.roughness ?? 0)) : 0;

  const featureKey = `${APPEARANCE_CACHE_PREFIX}|v${variation ? 1 : 0}|m${macro ? 1 : 0}|f${allowFlip}`;

  const apply = (shader: THREE.WebGLProgramParametersWithUniforms): void => {
    const head = `${variation ? "#define AP_VARIATION 1\n" : ""}${macro ? "#define AP_MACRO 1\n" : ""}`;
    if (variation) {
      shader.uniforms["uApFlip"] = { value: allowFlip };
      shader.uniforms["uApTone"] = { value: tone };
      shader.uniforms["uApRough"] = { value: rough };
      // 顶点侧翻转开关与片元共用同一语义（不同名避免 varying 冲突：uniform 名相同是允许的）。
      shader.uniforms["uApVertFlip"] = { value: allowFlip };
    }
    if (macro) {
      shader.uniforms["uApMacroInv"] = { value: 1 / meters };
      shader.uniforms["uApMacroStrength"] = { value: strength };
      shader.uniforms["uApMacroTint"] = { value: new THREE.Vector3(tint[0], tint[1], tint[2]) };
      shader.uniforms["uApMacroRough"] = { value: macroRough };
    }

    let vertex = shader.vertexShader;
    vertex = vertex.replace("#include <common>", `${head}#include <common>\n${APPEARANCE_COMMON_GLSL}\n${APPEARANCE_VERTEX_DECLS}`);
    vertex = vertex.replace("#include <uv_vertex>", `#include <uv_vertex>\n${APPEARANCE_VERTEX_UV_BODY}`);
    vertex = vertex.replace("#include <project_vertex>", `#include <project_vertex>\n${APPEARANCE_VERTEX_MACRO_BODY}`);
    shader.vertexShader = vertex;

    let fragment = shader.fragmentShader;
    fragment = fragment.replace(
      "#include <common>",
      `${head}#include <common>\n${APPEARANCE_COMMON_GLSL}\n${APPEARANCE_FRAGMENT_DECLS}`,
    );
    fragment = fragment.replace("#include <metalnessmap_fragment>", `#include <metalnessmap_fragment>\n${APPEARANCE_FRAGMENT_BODY}`);
    if (variation) fragment = patchNormalFlip(fragment);
    shader.fragmentShader = fragment;
  };

  material.onBeforeCompile = (shader, renderer) => {
    if (previousCompile) previousCompile.call(material, shader, renderer);
    apply(shader);
  };
  const baseKey = (): string => {
    if (typeof previousKey !== "function" || previousKey === THREE.Material.prototype.customProgramCacheKey) return "";
    return previousKey.call(material) ?? "";
  };
  material.customProgramCacheKey = () => `${baseKey()}|${featureKey}`;
  material.needsUpdate = true;

  return () => {
    material.onBeforeCompile = previousCompile;
    material.customProgramCacheKey = previousKey;
    material.needsUpdate = true;
  };
}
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
  /** 贴图随机化 L4：宏观相位盐（uint32；缺省 / 0 = 偏移 vec3(0)，canonical 零漂移）。 */
  readonly seed?: number;
}

/**
 * 运行时随机平铺声明（贴图随机化 L2 · appearance-v2）：
 * 以米制世界坐标（盒式投影）划分单元 → 单元哈希 → UV 偏移 + U 翻转 + 逐单元明度/粗糙微扰；
 * 世界坐标连续 → 跨件 / 跨合并桶无缝；关闭时 GLSL 与程序键逐字不变。
 */
export interface AppearanceStochasticSpec {
  readonly mode?: "cellOffset" | "cellVariant";
  /** 单元边长（米，0.5..64）。 */
  readonly cellMeters?: number;
  /** UV 偏移抖动（tile 单位，0..1）。 */
  readonly offsetJitter?: number;
  /** 是否允许逐单元 U 翻转（法线 x 同步取反）。 */
  readonly flipJitter?: boolean;
  /** 逐单元明度微扰 ±（0..0.2）。 */
  readonly toneJitter?: number;
  /** 逐单元粗糙度微扰 ±（0..0.2）。 */
  readonly roughJitter?: number;
  /** 单元哈希盐（uint32；缺省 0）。 */
  readonly seed?: number;
  /** P4 变体集：atlas 单元数（0=单层，2=2×1，4=2×2）。 */
  readonly atlasCells?: number;
  /** P4 cellVariant 模式使用的变体层数（1..4）。 */
  readonly variantCount?: number;
  /** P4 逐单元 90° 旋转（法线/切向联动）。 */
  readonly rot90Jitter?: boolean;
  /** P4 逐件 90° 旋转（variation.rot90）。 */
  readonly rot90?: boolean;
}

export interface AppearanceInstallOptions {
  readonly variation?: AppearanceVariationSpec;
  readonly macro?: AppearanceMacroSpec;
  readonly stochastic?: AppearanceStochasticSpec;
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
#ifdef AP_STOCHASTIC
varying vec3 vApStWorldPos;
varying vec3 vApStWorldN;
#endif
`;

const APPEARANCE_STOCHASTIC_FRAGMENT_DECLS = /* glsl */ `
#ifdef AP_STOCHASTIC
varying vec3 vApStWorldPos;
varying vec3 vApStWorldN;
uniform float uApStInvCell;
uniform float uApStOffset;
uniform float uApStFlip;
uniform float uApStTone;
uniform float uApStRough;
uniform float uApStSeed;
uniform float uApStAtlas;
uniform float uApStMode;
uniform float uApStVariantCount;
uniform float uApStRot90;
// 与米制 UV 同源的盒式投影（法线主轴取面）：y 主 → xz；x 主 → zy；否则 xy。
vec2 apStProjP(vec3 p, vec3 n) {
  vec3 a = abs(n);
  if (a.y >= a.x && a.y >= a.z) return p.xz;
  if (a.x >= a.z) return p.zy;
  return p.xy;
}
// 单元哈希：xy=偏移（0..1 tile）、z=翻转位（0..1）、w=明度/粗糙位（0..1）。
vec4 apStInfo() {
  vec2 cell = floor(apStProjP(vApStWorldPos, vApStWorldN) * uApStInvCell);
  vec3 c = vec3(cell, uApStSeed);
  float h1 = apHash13(c);
  float h2 = apHash13(c + vec3(17.3, 31.7, 3.1));
  float h3 = apHash13(c + vec3(5.9, 11.3, 7.7));
  float h4 = apHash13(c + vec3(23.1, 41.9, 1.3));
  return vec4(h1, h2, h3, h4);
}
// P4：0..3 的 90° 旋转量（逐单元哈希；关闭时恒 0）。
float apStRot() {
  if (uApStRot90 < 0.5) return 0.0;
  return floor(apHash13(vec3(floor(apStProjP(vApStWorldPos, vApStWorldN) * uApStInvCell), uApStSeed + 9.1)) * 4.0);
}
vec2 apStRotUv(vec2 uv, float k) {
  if (k < 0.5) return uv;
  if (k < 1.5) return vec2(-uv.y, uv.x);
  if (k < 2.5) return -uv;
  return vec2(uv.y, -uv.x);
}
float apStAtlasVariant(vec4 inf) {
  if (uApStAtlas < 0.5) return 0.0;
  float base = 0.0;
#ifdef AP_VARIATION
  base = floor(vSVar.z + 0.0001);
#endif
  if (uApStMode > 0.5) return floor(inf.y * uApStVariantCount);
  return mod(base, uApStVariantCount);
}
vec2 apStAtlasMap(vec2 uv, float variantIdx) {
  if (uApStAtlas < 0.5) return uv;
  vec2 cells = uApStAtlas > 2.5 ? vec2(2.0, 2.0) : vec2(2.0, 1.0);
  vec2 cell = vec2(mod(variantIdx, cells.x), floor(variantIdx / cells.x));
  return (fract(uv) + cell) / cells;
}
vec2 apStUv(vec2 uvTile) {
  vec4 inf = apStInfo();
  float flip = step(0.5, inf.z) * uApStFlip;
  float cv = uApStMode > 0.5 ? 1.0 : 0.0;
  vec2 off = inf.xy * uApStOffset * (1.0 - cv);
  vec2 ruv = vec2(mix(uvTile.x, -uvTile.x, flip), uvTile.y) + off;
  ruv = apStRotUv(ruv, apStRot());
  return apStAtlasMap(ruv, apStAtlasVariant(inf));
}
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
uniform vec3 uApMacroSeed;
#endif
`;

/** L4：macroSeed(uint32) → 噪声域偏移 vec3（与 decl-material runtimePlan 同公式；0 → vec3(0) 零漂移）。 */
function macroSeedVec3(seed: number | undefined): [number, number, number] {
  if (typeof seed !== "number" || !Number.isFinite(seed) || seed <= 0) return [0, 0, 0];
  const s = seed >>> 0;
  return [
    ((s & 0xff) / 255) * 61.3,
    (((s >>> 8) & 0xff) / 255) * 47.1 + (((s >>> 24) & 0xff) / 255) * 13.7,
    (((s >>> 16) & 0xff) / 255) * 53.7,
  ];
}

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

const APPEARANCE_VERTEX_STOCHASTIC_BODY = /* glsl */ `
#ifdef AP_STOCHASTIC
vec4 apStWorld = vec4(transformed, 1.0);
vec3 apStNrm = objectNormal;
#ifdef USE_INSTANCING
apStWorld = instanceMatrix * apStWorld;
apStNrm = mat3(instanceMatrix) * apStNrm;
#endif
vApStWorldPos = (modelMatrix * apStWorld).xyz;
vApStWorldN = normalize(mat3(modelMatrix) * apStNrm);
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
#ifdef AP_STOCHASTIC
{
  // 逐单元明度/粗糙微扰（与 UV 偏移同哈希单元）：即使平铺结构对齐，相邻单元也不再同亮同糙。
  float apStW = (apStInfo().w - 0.5) * 2.0;
  diffuseColor.rgb *= 1.0 + apStW * uApStTone;
  roughnessFactor = clamp(roughnessFactor * (1.0 + apStW * uApStRough), 0.02, 1.0);
}
#endif
#ifdef AP_MACRO
{
  float apMacroN = apFbm2(vApWorldPos * uApMacroInv + vec3(13.7, 7.3, 3.1) + uApMacroSeed);
  float apMacroW = (apMacroN - 0.5) * 2.0;
  float apTintW = clamp(apMacroW * uApMacroStrength, -1.0, 1.0);
  diffuseColor.rgb *= mix(vec3(1.0), uApMacroTint, apTintW);
  roughnessFactor = clamp(roughnessFactor * (1.0 + apMacroW * uApMacroRough), 0.02, 1.0);
}
#endif
`;

const NORMAL_MAP_LINE = "vec3 mapN = texture2D( normalMap, vNormalMapUv ).xyz * 2.0 - 1.0;";

/** 贴图采样改写：给 chunk 内指定采样调用套上 `apStUv(...)`（只在 AP_STOCHASTIC 安装时调用）。 */
function patchChunkSample(
  source: string,
  includeName: string,
  chunkName: string,
  from: string,
  to: string,
): string {
  const includeTag = `#include <${includeName}>`;
  if (!source.includes(includeTag)) return source;
  const chunk = (THREE.ShaderChunk as unknown as Record<string, string>)[chunkName];
  if (!chunk || !chunk.includes(from)) return source;
  return source.replace(includeTag, chunk.split(from).join(to));
}

function patchNormalMaps(source: string, variation: boolean, stochastic: boolean): string {
  const chunk = THREE.ShaderChunk.normal_fragment_maps;
  if (!chunk || !chunk.includes(NORMAL_MAP_LINE)) return source;
  if (!variation && !stochastic) return source;
  let line = NORMAL_MAP_LINE;
  if (stochastic) line = line.replace("vNormalMapUv", "apStUv( vNormalMapUv )");
  if (variation) {
    line += `
#ifdef AP_VARIATION
	if ( step( 0.25, fract( vSVar.z ) ) * uApFlip > 0.5 ) mapN.x = -mapN.x;
#endif`;
  }
  if (stochastic) {
    line += `
#ifdef AP_STOCHASTIC
	{
		float apStK = apStRot();
		vec2 apStQ = mapN.xy;
		if ( apStK > 2.5 ) apStQ = vec2( -apStQ.y, apStQ.x );
		else if ( apStK > 1.5 ) apStQ = -apStQ;
		else if ( apStK > 0.5 ) apStQ = vec2( apStQ.y, -apStQ.x );
		if ( apStInfo().z > 0.5 && uApStFlip > 0.5 ) apStQ.x = -apStQ.x;
		mapN.xy = apStQ;
	}
#endif`;
  }
  let patched = chunk.replace(NORMAL_MAP_LINE, line);
  if (stochastic) {
    // 对象空间分支（极少数）同样套单元偏移，保证 normalMap 与 albedo/ORM 同 UV。
    patched = patched.split("texture2D( normalMap, vNormalMapUv )").join("texture2D( normalMap, apStUv( vNormalMapUv ) )");
  }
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
  const stochastic = options.stochastic
    ? { ...options.stochastic, mode: options.stochastic.mode ?? "cellOffset" }
    : null;
  if (!variation && !macro && !stochastic) return () => {};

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
  const macroSeed = macro ? macroSeedVec3(macro.seed) : [0, 0, 0];
  const stCell = stochastic ? Math.max(0.5, Math.min(64, stochastic.cellMeters ?? 4)) : 1;
  const stOffset = stochastic ? clamp01(stochastic.offsetJitter ?? 1) : 0;
  const stFlip = stochastic && stochastic.flipJitter !== false ? 1 : 0;
  const stTone = stochastic ? Math.min(0.2, Math.max(0, stochastic.toneJitter ?? 0.06)) : 0;
  const stRough = stochastic ? Math.min(0.2, Math.max(0, stochastic.roughJitter ?? 0.04)) : 0;
  const stSeed =
    stochastic && typeof stochastic.seed === "number" && Number.isFinite(stochastic.seed)
      ? Math.abs(Math.trunc(stochastic.seed)) % 1024
      : 0;
  const stAtlas = stochastic ? (stochastic.atlasCells === 4 ? 4 : stochastic.atlasCells === 2 ? 2 : 0) : 0;
  const stMode = stochastic?.mode === "cellVariant" ? 1 : 0;
  const stVariantCount = stochastic ? Math.max(1, Math.min(4, Math.trunc(stochastic.variantCount ?? (stMode ? 2 : 1)))) : 1;
  const stRot = stochastic && (stochastic.rot90Jitter === true || stochastic.rot90 === true) ? 1 : 0;

  const featureKey = `${APPEARANCE_CACHE_PREFIX}|v${variation ? 1 : 0}|m${macro ? 1 : 0}|f${allowFlip}${stochastic ? "|st1" : ""}${stAtlas ? `|a${stAtlas}` : ""}${stMode ? "|cv" : ""}${stRot ? "|r90" : ""}`;

  const apply = (shader: THREE.WebGLProgramParametersWithUniforms): void => {
    const head = `${variation ? "#define AP_VARIATION 1\n" : ""}${macro ? "#define AP_MACRO 1\n" : ""}${stochastic ? "#define AP_STOCHASTIC 1\n" : ""}`;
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
      shader.uniforms["uApMacroSeed"] = { value: new THREE.Vector3(macroSeed[0], macroSeed[1], macroSeed[2]) };
    }
    if (stochastic) {
      shader.uniforms["uApStInvCell"] = { value: 1 / stCell };
      shader.uniforms["uApStOffset"] = { value: stOffset };
      shader.uniforms["uApStFlip"] = { value: stFlip };
      shader.uniforms["uApStTone"] = { value: stTone };
      shader.uniforms["uApStRough"] = { value: stRough };
      shader.uniforms["uApStSeed"] = { value: stSeed };
      shader.uniforms["uApStAtlas"] = { value: stAtlas };
      shader.uniforms["uApStMode"] = { value: stMode };
      shader.uniforms["uApStVariantCount"] = { value: stVariantCount };
      shader.uniforms["uApStRot90"] = { value: stRot };
    }

    let vertex = shader.vertexShader;
    vertex = vertex.replace("#include <common>", `${head}#include <common>\n${APPEARANCE_COMMON_GLSL}\n${APPEARANCE_VERTEX_DECLS}`);
    vertex = vertex.replace("#include <uv_vertex>", `#include <uv_vertex>\n${APPEARANCE_VERTEX_UV_BODY}`);
    vertex = vertex.replace("#include <project_vertex>", `#include <project_vertex>\n${APPEARANCE_VERTEX_MACRO_BODY}${APPEARANCE_VERTEX_STOCHASTIC_BODY}`);
    shader.vertexShader = vertex;

    let fragment = shader.fragmentShader;
    fragment = fragment.replace(
      "#include <common>",
      `${head}#include <common>\n${APPEARANCE_COMMON_GLSL}\n${APPEARANCE_FRAGMENT_DECLS}${stochastic ? "\n" + APPEARANCE_STOCHASTIC_FRAGMENT_DECLS : ""}`,
    );
    fragment = fragment.replace("#include <metalnessmap_fragment>", `#include <metalnessmap_fragment>\n${APPEARANCE_FRAGMENT_BODY}`);
    if (stochastic) {
      // 单元哈希采样：5 张同名 UV 贴图统一走 apStUv，法线 x 随逐单元翻转同步。
      fragment = patchChunkSample(fragment, "map_fragment", "map_fragment", "texture2D( map, vMapUv )", "texture2D( map, apStUv( vMapUv ) )");
      fragment = patchChunkSample(fragment, "roughnessmap_fragment", "roughnessmap_fragment", "texture2D( roughnessMap, vRoughnessMapUv )", "texture2D( roughnessMap, apStUv( vRoughnessMapUv ) )");
      fragment = patchChunkSample(fragment, "metalnessmap_fragment", "metalnessmap_fragment", "texture2D( metalnessMap, vMetalnessMapUv )", "texture2D( metalnessMap, apStUv( vMetalnessMapUv ) )");
      fragment = patchChunkSample(fragment, "aomap_fragment", "aomap_fragment", "texture2D( aoMap, vAoMapUv )", "texture2D( aoMap, apStUv( vAoMapUv ) )");
    }
    fragment = patchNormalMaps(fragment, Boolean(variation), Boolean(stochastic));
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


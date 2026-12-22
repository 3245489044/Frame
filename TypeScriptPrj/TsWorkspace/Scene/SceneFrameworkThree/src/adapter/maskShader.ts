/**
 * 几何遮罩着色层（P2-G）：消费几何顶点属性 `_GMASK`（VEC4：x=凸曲率 y=边缘 z=凹槽 w=预留），
 * 在表面颜色阶段叠三件事：
 * - `edge`：棱角磨白（向浅暖灰提亮并降饱和 → 3A 的边沿掉漆/磨损）；
 * - `cavity`：凹槽积灰（压暗 + 偏暖 → 阴角脏污）；
 * - `curv`：凸起磨光（轻微提亮）。
 *
 * 只有声明 `surface.mask` 的材质才会装这一层；网格不带 `_GMASK` 时 attribute 缺省为 (0,0,0,0)，
 * 整个效果自动关闭，不靠额外 uniform 开关。钩子选在 `<common>` / `<project_vertex>` / `<color_fragment>`，
 * 避开 triplanar/grain 已占用的 `<begin_vertex>` / `<map_fragment>`，可与之任意顺序组合。
 */
import * as THREE from "three";

const MASK_CACHE_PREFIX = "gmask-v1";

export interface MaskInstallOptions {
  /** 棱角磨白强度 0..1，默认 0.35。 */
  readonly edgeWear?: number;
  /** 凹槽积灰强度 0..1，默认 0.45。 */
  readonly cavityDirt?: number;
  /** 凸起磨光强度 0..1，默认 0.25。 */
  readonly curvaturePolish?: number;
}

const MASK_VERTEX_DECLS = `
attribute vec4 _GMASK;
varying vec4 vGMask;
`;

const MASK_FRAGMENT_DECLS = `
varying vec4 vGMask;
uniform float uMaskEdge;
uniform float uMaskCavity;
uniform float uMaskCurvature;
`;

const MASK_FRAGMENT_BODY = `
// 边缘主要靠屏幕空间法线导数定位（低模盒面内部只有角点，纯顶点插值会整面拉满）；
// vGMask.y 只作为调制系数，保留通道语义同时不把整块平面判成棱角。
vec3 gmaskN = normalize(vNormal);
float gmaskEdgeD = clamp(length(fwidth(gmaskN)) * 3.0, 0.0, 1.0);
float gmaskEdge = gmaskEdgeD * (0.6 + 0.4 * clamp(vGMask.y, 0.0, 1.0)) * uMaskEdge;
float gmaskCavity = clamp(vGMask.z, 0.0, 1.0) * uMaskCavity;
float gmaskCurv = clamp(vGMask.x, 0.0, 1.0) * uMaskCurvature;
vec3 gmaskEdgeTint = vec3(0.62, 0.60, 0.55);
diffuseColor.rgb = mix(diffuseColor.rgb, mix(diffuseColor.rgb, gmaskEdgeTint, 0.55), gmaskEdge);
diffuseColor.rgb = mix(diffuseColor.rgb, diffuseColor.rgb * vec3(0.86, 0.82, 0.74), gmaskCavity);
diffuseColor.rgb *= 1.0 - 0.45 * gmaskCavity;
diffuseColor.rgb *= 1.0 + 0.05 * gmaskCurv;
`;

/** 把几何遮罩着色层装到 MeshStandardMaterial 上（组合已有 onBeforeCompile）。返回卸载函数。 */
export function installMaskShader(
  material: THREE.MeshStandardMaterial,
  options: MaskInstallOptions = {},
): () => void {
  const previousCompile = material.onBeforeCompile;
  const previousKey = material.customProgramCacheKey;
  const edge = Math.min(1, Math.max(0, options.edgeWear ?? 0.35));
  const cavity = Math.min(1, Math.max(0, options.cavityDirt ?? 0.45));
  const curvature = Math.min(1, Math.max(0, options.curvaturePolish ?? 0.25));
  const key = MASK_CACHE_PREFIX;

  const apply = (shader: THREE.WebGLProgramParametersWithUniforms): void => {
    shader.uniforms["uMaskEdge"] = { value: edge };
    shader.uniforms["uMaskCavity"] = { value: cavity };
    shader.uniforms["uMaskCurvature"] = { value: curvature };
    shader.vertexShader = shader.vertexShader
      .replace("#include <common>", `#include <common>\n${MASK_VERTEX_DECLS}`)
      .replace("#include <project_vertex>", "#include <project_vertex>\nvGMask = _GMASK;");
    shader.fragmentShader = shader.fragmentShader
      .replace("#include <common>", `#include <common>\n${MASK_FRAGMENT_DECLS}`)
      .replace("#include <color_fragment>", `#include <color_fragment>\n${MASK_FRAGMENT_BODY}`);
  };

  material.onBeforeCompile = (shader, renderer) => {
    if (previousCompile) previousCompile.call(material, shader, renderer);
    apply(shader);
  };
  const baseKey = (): string => {
    if (typeof previousKey !== "function" || previousKey === THREE.Material.prototype.customProgramCacheKey) return "";
    return previousKey.call(material) ?? "";
  };
  material.customProgramCacheKey = () => `${baseKey()}|${key}`;
  material.needsUpdate = true;

  return () => {
    material.onBeforeCompile = previousCompile;
    material.customProgramCacheKey = previousKey;
    material.needsUpdate = true;
  };
}
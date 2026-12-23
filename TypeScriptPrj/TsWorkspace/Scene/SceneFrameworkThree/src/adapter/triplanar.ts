/**
 * 石材多切面投影（dominant-axis world/object projection）。
 *
 * 解决什么问题：产品几何的 TEXCOORD_0 是逐面 0..1 的独立 UV 岛，石材预设按"米制平面坐标"
 * 生成，贴上去后在顶/侧/倒角/旋转件上石块大小与灰缝方向各不相同。
 * 本模块不改网格与 UV：按世界（或物体）位置与法线构造米制投影帧，选择一个主轴平面采样
 * 同一张 2D 程序化贴图；竖直面的 v 永远是世界上方向，层叠盒的灰缝按世界高度自动对齐。
 *
 * 采用主轴硬选择（dominant）而不是三平面混合：
 * - 轴对齐面权重天然为 1，采样次数与旧 UV 路径相同（每图 1 次）；
 * - 45° 倒角/圆角带延续相邻大面的投影，不会出现 50/50 双影；
 * - 斜面的投影拉伸上限为 1/cos(45°)≈1.41，对不规则石纹可接受。
 */

import * as THREE from "three";

export type ProjectionSpace = "world" | "object";

export interface SurfaceProjectionFaceRoles {
  /** 顶面（法线朝上）参数差量：合并到基础 params 上生成独立贴图。 */
  readonly top?: Readonly<Record<string, unknown>>;
  /** 底面（法线朝下）参数差量。 */
  readonly bottom?: Readonly<Record<string, unknown>>;
  /** 端面（法线沿纹轴方向，`|dot(N, grainDir)| > 0.86`）参数差量；仅 `mode:"grain"` 允许。 */
  readonly endGrain?: Readonly<Record<string, unknown>>;
}

/** 与 SceneBake `SurfaceDecl.projection` 一一对应（写进 GLB extras.surface.projection）。 */
export interface SurfaceProjection {
  readonly mode?: "uv" | "triplanar" | "grain";
  readonly space?: ProjectionSpace;
  /** `mode:"grain"` 的纹轴来源：`auto` = 零件 AABB 最长轴（烘焙端写 TEXCOORD_1）。 */
  readonly grainAxis?: "auto" | "x" | "y" | "z";
  readonly tileMeters?: number | readonly [number, number];
  readonly upAxis?: "y";
  readonly blend?: "dominant";
  readonly faceRoles?: SurfaceProjectionFaceRoles;
}

export interface ResolvedTriplanarProjection {
  readonly mode: "triplanar";
  readonly space: ProjectionSpace;
  readonly tileMeters: number;
  readonly upAxis: "y";
  readonly blend: "dominant";
  readonly faceRoles?: Pick<SurfaceProjectionFaceRoles, "top" | "bottom">;
}

export interface ResolvedGrainProjection {
  readonly mode: "grain";
  readonly space: ProjectionSpace;
  /** `[沿纹, 横纹]`：沿纹与横纹各一张 tile 的物理边长（米）。 */
  readonly tileMeters: readonly [number, number];
  readonly grainAxis: "auto" | "x" | "y" | "z";
  readonly faceRoles?: Pick<SurfaceProjectionFaceRoles, "top" | "bottom" | "endGrain">;
}

export type ResolvedProjection = ResolvedTriplanarProjection | ResolvedGrainProjection;

export const DEFAULT_TILE_METERS = 2;

function validTileMeters(value: unknown): value is number {
  return typeof value === "number" && Number.isFinite(value) && value > 0.02 && value <= 100;
}

/** 解析并校验投影声明；缺省/uv 模式返回 null（走旧 UV 路径）。 */
export function resolveProjection(projection: SurfaceProjection | undefined): ResolvedProjection | null {
  if (!projection) return null;
  const mode = projection.mode ?? "uv";
  if (mode === "uv") return null;
  if (mode !== "triplanar" && mode !== "grain") throw new Error(`未知投影模式: ${String(mode)}`);
  if (mode === "grain") return resolveGrainProjection(projection);
  const space = projection.space ?? "world";
  if (space !== "world" && space !== "object") throw new Error(`未知投影空间: ${String(space)}`);
  const rawTile = projection.tileMeters ?? DEFAULT_TILE_METERS;
  if (Array.isArray(rawTile)) throw new Error("projection.mode=triplanar 的 tileMeters 仅支持标量");
  if (!validTileMeters(rawTile)) throw new Error(`projection.tileMeters 非法: ${String(rawTile)}`);
  const tileMeters = rawTile;
  const upAxis = projection.upAxis ?? "y";
  if (upAxis !== "y") throw new Error(`projection.upAxis 目前仅支持 "y": ${String(upAxis)}`);
  const blend = projection.blend ?? "dominant";
  if (blend !== "dominant") throw new Error(`projection.blend 目前仅支持 "dominant": ${String(blend)}`);
  const roles = projection.faceRoles;
  if (roles !== undefined) {
    if (!roles || typeof roles !== "object") throw new Error("projection.faceRoles 必须是对象");
    for (const key of Object.keys(roles)) {
      if (key !== "top" && key !== "bottom") throw new Error(`projection.faceRoles 不支持角色 "${key}"`);
      const value = (roles as Record<string, unknown>)[key];
      if (value !== undefined && (value === null || typeof value !== "object" || Array.isArray(value))) {
        throw new Error(`projection.faceRoles.${key} 必须是参数对象`);
      }
    }
  }
  return { mode: "triplanar", space, tileMeters, upAxis, blend, ...(roles ? { faceRoles: roles } : {}) };
}

function resolveGrainProjection(projection: SurfaceProjection): ResolvedGrainProjection {
  const space = projection.space ?? "object";
  if (space !== "world" && space !== "object") throw new Error(`未知投影空间: ${String(space)}`);
  if (projection.upAxis !== undefined || projection.blend !== undefined) {
    throw new Error("projection.mode=grain 不支持 upAxis/blend");
  }
  const rawTile = projection.tileMeters ?? DEFAULT_TILE_METERS;
  let tileMeters: readonly [number, number];
  if (Array.isArray(rawTile)) {
    if (rawTile.length !== 2 || !validTileMeters(rawTile[0]) || !validTileMeters(rawTile[1])) {
      throw new Error(`projection.tileMeters 非法: ${JSON.stringify(rawTile)}`);
    }
    tileMeters = [rawTile[0], rawTile[1]];
  } else if (validTileMeters(rawTile)) {
    tileMeters = [rawTile, rawTile];
  } else {
    throw new Error(`projection.tileMeters 非法: ${String(rawTile)}`);
  }
  const grainAxis = projection.grainAxis ?? "auto";
  if (grainAxis !== "auto" && grainAxis !== "x" && grainAxis !== "y" && grainAxis !== "z") {
    throw new Error(`projection.grainAxis 非法: ${String(grainAxis)}`);
  }
  const roles = projection.faceRoles;
  if (roles !== undefined) {
    if (!roles || typeof roles !== "object") throw new Error("projection.faceRoles 必须是对象");
    for (const key of Object.keys(roles)) {
      if (key !== "top" && key !== "bottom" && key !== "endGrain") {
        throw new Error(`projection.faceRoles 不支持角色 "${key}"`);
      }
      const value = (roles as Record<string, unknown>)[key];
      if (value !== undefined && (value === null || typeof value !== "object" || Array.isArray(value))) {
        throw new Error(`projection.faceRoles.${key} 必须是参数对象`);
      }
    }
  }
  return {
    mode: "grain",
    space,
    tileMeters,
    grainAxis,
    ...(roles ? { faceRoles: roles as ResolvedGrainProjection["faceRoles"] } : {}),
  };
}

export interface Vec3TupleLike extends Array<number> {
  0: number;
  1: number;
  2: number;
}

export interface ProjectionFrame {
  /** 贴图水平坐标（tile 单位）。 */
  readonly u: number;
  /** 贴图竖直坐标（tile 单位；竖直面上对应世界/物体 +Y）。 */
  readonly v: number;
  /** 贴图 u 方向对应的空间切向量。 */
  readonly T: readonly [number, number, number];
  /** 贴图 v 方向对应的空间副切向量。 */
  readonly B: readonly [number, number, number];
  /** 投影主轴法线（带符号的单位向量）。 */
  readonly N: readonly [number, number, number];
  readonly axis: "x" | "y" | "z";
}

function normalize3(v: readonly [number, number, number]): [number, number, number] {
  const len = Math.hypot(v[0], v[1], v[2]);
  return len > 1e-12 ? [v[0] / len, v[1] / len, v[2] / len] : [0, 1, 0];
}

function cross3(a: readonly [number, number, number], b: readonly [number, number, number]): [number, number, number] {
  return [a[1] * b[2] - a[2] * b[1], a[2] * b[0] - a[0] * b[2], a[0] * b[1] - a[1] * b[0]];
}

function dot3(a: readonly [number, number, number], b: readonly [number, number, number]): number {
  return a[0] * b[0] + a[1] * b[1] + a[2] * b[2];
}

/**
 * 构造投影帧（与 triplanar GLSL 中的 triFrame 同一套公式）。
 * - 竖直面（±X/±Z）：B=Y 投影（即 +Y），T=B×N，保证 T×B=N 且 v 朝上；
 * - 顶/底面（±Y）：T=+X，B=N×T（+Y 面为 -Z，-Y 面为 +Z）。
 */
export function projectionFrame(
  position: readonly [number, number, number],
  normal: readonly [number, number, number],
  tileMeters: number,
): ProjectionFrame {
  const n = normalize3(normal);
  const an: [number, number, number] = [Math.abs(n[0]), Math.abs(n[1]), Math.abs(n[2])];
  const tile = Math.max(1e-6, tileMeters);
  let N: [number, number, number];
  let T: [number, number, number];
  let B: [number, number, number];
  let axis: "x" | "y" | "z";

  if (an[0] >= an[1] && an[0] >= an[2]) {
    axis = "x";
    N = [n[0] >= 0 ? 1 : -1, 0, 0];
    const up: [number, number, number] = [0, 1, 0];
    const ny = dot3(N, up);
    B = normalize3([up[0] - N[0] * ny, up[1] - N[1] * ny, up[2] - N[2] * ny]);
    T = cross3(B, N);
  } else if (an[1] >= an[2]) {
    axis = "y";
    N = [0, n[1] >= 0 ? 1 : -1, 0];
    T = [1, 0, 0];
    B = cross3(N, T);
  } else {
    axis = "z";
    N = [0, 0, n[2] >= 0 ? 1 : -1];
    const up: [number, number, number] = [0, 1, 0];
    const ny = dot3(N, up);
    B = normalize3([up[0] - N[0] * ny, up[1] - N[1] * ny, up[2] - N[2] * ny]);
    T = cross3(B, N);
  }
  return {
    u: dot3(position, T) / tile,
    v: dot3(position, B) / tile,
    T,
    B,
    N,
    axis,
  };
}

/** 把切空间法线贴图值 (nx,ny,nz) 经投影帧还原到世界/物体空间并重归一化（UDN 思路）。 */
export function perturbNormalFromFrame(
  frame: ProjectionFrame,
  mapN: readonly [number, number, number],
  normalScale = 1,
): [number, number, number] {
  const x = mapN[0] * normalScale;
  const y = mapN[1] * normalScale;
  const z = mapN[2];
  return normalize3([
    frame.T[0] * x + frame.B[0] * y + frame.N[0] * z,
    frame.T[1] * x + frame.B[1] * y + frame.N[1] * z,
    frame.T[2] * x + frame.B[2] * y + frame.N[2] * z,
  ]);
}

/** 切面角色权重：仅用于按世界法线 Y 混合 top/bottom 贴图，墙面权重 = 1 - top - bottom。 */
export function roleWeights(normalY: number): { top: number; bottom: number; wall: number } {
  const s = (edge0: number, edge1: number, x: number): number => {
    const t = Math.min(1, Math.max(0, (x - edge0) / (edge1 - edge0)));
    return t * t * (3 - 2 * t);
  };
  const top = s(0.62, 0.86, normalY);
  const bottom = s(0.62, 0.86, -normalY);
  return { top, bottom, wall: 1 - top - bottom };
}

/* ───────────────────────── 着色器注入 ───────────────────────── */

const TRIPLANAR_CACHE_PREFIX = "triplanar-v1";

const FRAGMENT_DECLS = /* glsl */ `
varying vec3 vTriPosW;
varying vec3 vTriNormalW;
#ifdef TRI_OBJECT
varying vec3 vTriPosO;
varying vec3 vTriNormalO;
varying vec3 vTriO2Wx;
varying vec3 vTriO2Wy;
varying vec3 vTriO2Wz;
#endif
uniform float uTriTileMeters;
#ifdef TRI_ROLE_TOP
uniform sampler2D uTriTopMap;
uniform sampler2D uTriTopNormalMap;
uniform sampler2D uTriTopOrmMap;
#endif
#ifdef TRI_ROLE_BOTTOM
uniform sampler2D uTriBottomMap;
uniform sampler2D uTriBottomNormalMap;
uniform sampler2D uTriBottomOrmMap;
#endif

void triFrame(vec3 p, vec3 n, out vec2 uv, out vec3 T, out vec3 B, out vec3 N) {
  vec3 an = abs(n);
  if (an.x >= an.y && an.x >= an.z) {
    N = vec3(n.x >= 0.0 ? 1.0 : -1.0, 0.0, 0.0);
    vec3 up = vec3(0.0, 1.0, 0.0);
    B = normalize(up - N * dot(N, up));
    T = cross(B, N);
  } else if (an.y >= an.z) {
    N = vec3(0.0, n.y >= 0.0 ? 1.0 : -1.0, 0.0);
    T = vec3(1.0, 0.0, 0.0);
    B = cross(N, T);
  } else {
    N = vec3(0.0, 0.0, n.z >= 0.0 ? 1.0 : -1.0);
    vec3 up = vec3(0.0, 1.0, 0.0);
    B = normalize(up - N * dot(N, up));
    T = cross(B, N);
  }
  uv = vec2(dot(p, T), dot(p, B)) / max(uTriTileMeters, 1e-4);
}
`;

const VERTEX_BODY = /* glsl */ `
#include <begin_vertex>
{
  mat3 triO2W = mat3(modelMatrix);
  vec3 triWPos = transformed;
  vec3 triWNormal = objectNormal;
  #ifdef USE_INSTANCING
  triWPos = (instanceMatrix * vec4(triWPos, 1.0)).xyz;
  triWNormal = mat3(instanceMatrix) * triWNormal;
  triO2W = triO2W * mat3(instanceMatrix);
  #endif
  #ifdef TRI_OBJECT
  // 物体空间坐标换成米制：量化 GLB 的节点常带 1e-5 量级缩放，直接用局部坐标会让
  // 投影尺度差几个数量级；这里保留局部朝向、只乘回各轴长度（忽略平移）。
  vec3 triScale = vec3(length(triO2W[0]), length(triO2W[1]), length(triO2W[2]));
  vTriPosO = transformed * triScale;
  vTriNormalO = normalize(objectNormal);
  #endif
  triWPos = (modelMatrix * vec4(triWPos, 1.0)).xyz;
  vTriPosW = triWPos;
  vTriNormalW = normalize(mat3(modelMatrix) * triWNormal);
  #ifdef TRI_OBJECT
  vTriO2Wx = triO2W[0];
  vTriO2Wy = triO2W[1];
  vTriO2Wz = triO2W[2];
  #endif
}
`;

const FRAGMENT_MAP_BODY = /* glsl */ `
vec3 triP = vTriPosW;
vec3 triN = normalize(vTriNormalW);
#ifdef TRI_OBJECT
triP = vTriPosO;
triN = normalize(vTriNormalO);
#endif
vec2 triUv;
vec3 triT;
vec3 triB;
vec3 triNProj;
triFrame(triP, triN, triUv, triT, triB, triNProj);
#ifdef AP_VARIATION
triUv = apApplyUv(triUv, vSVar, uApFlip, triT);
#endif
vec3 triWorldN = normalize(vTriNormalW);
float triTopW = smoothstep(0.62, 0.86, triWorldN.y);
float triBotW = smoothstep(0.62, 0.86, -triWorldN.y);

#ifdef USE_MAP
vec4 triAlbedo = texture2D(map, triUv);
#ifdef TRI_ROLE_TOP
triAlbedo = mix(triAlbedo, texture2D(uTriTopMap, triUv), triTopW);
#endif
#ifdef TRI_ROLE_BOTTOM
triAlbedo = mix(triAlbedo, texture2D(uTriBottomMap, triUv), triBotW);
#endif
diffuseColor *= triAlbedo;
#endif
`;

const FRAGMENT_ROUGHNESS_BODY = /* glsl */ `
float roughnessFactor = roughness;
vec4 triOrm = vec4(1.0);
#ifdef USE_ROUGHNESSMAP
triOrm = texture2D(roughnessMap, triUv);
#ifdef TRI_ROLE_TOP
triOrm = mix(triOrm, texture2D(uTriTopOrmMap, triUv), triTopW);
#endif
#ifdef TRI_ROLE_BOTTOM
triOrm = mix(triOrm, texture2D(uTriBottomOrmMap, triUv), triBotW);
#endif
roughnessFactor *= triOrm.g;
#endif
`;

const FRAGMENT_METALNESS_BODY = /* glsl */ `
float metalnessFactor = metalness;
#ifdef USE_METALNESSMAP
metalnessFactor *= triOrm.b;
#endif
`;

const FRAGMENT_AO_BODY = /* glsl */ `
#ifdef USE_AOMAP
float ambientOcclusion = ( triOrm.r - 1.0 ) * aoMapIntensity + 1.0;
reflectedLight.indirectDiffuse *= ambientOcclusion;
#if defined( USE_CLEARCOAT )
  clearcoatSpecularIndirect *= ambientOcclusion;
#endif
#if defined( USE_SHEEN )
  sheenSpecularIndirect *= ambientOcclusion;
#endif
#if defined( USE_ENVMAP ) && defined( STANDARD )
  float dotNV = saturate( dot( geometryNormal, geometryViewDir ) );
  reflectedLight.indirectSpecular *= computeSpecularOcclusion( dotNV, ambientOcclusion, material.roughness );
#endif
#endif
`;

const FRAGMENT_NORMAL_BODY = /* glsl */ `
#ifdef USE_NORMALMAP
vec3 triMapN = texture2D(normalMap, triUv).xyz * 2.0 - 1.0;
#ifdef TRI_ROLE_TOP
triMapN = mix(triMapN, texture2D(uTriTopNormalMap, triUv).xyz * 2.0 - 1.0, triTopW);
#endif
#ifdef TRI_ROLE_BOTTOM
triMapN = mix(triMapN, texture2D(uTriBottomNormalMap, triUv).xyz * 2.0 - 1.0, triBotW);
#endif
triMapN.xy *= normalScale;
vec3 triPerturbed = normalize(triT * triMapN.x + triB * triMapN.y + triNProj * triMapN.z);
#ifdef TRI_OBJECT
mat3 triO2W = mat3(vTriO2Wx, vTriO2Wy, vTriO2Wz);
triPerturbed = normalize(triO2W * triPerturbed);
#endif
#ifdef DOUBLE_SIDED
if (!gl_FrontFacing) triPerturbed = -triPerturbed;
#endif
normal = normalize((viewMatrix * vec4(triPerturbed, 0.0)).xyz);
#endif
`;

export interface TriplanarRoleMaps {
  readonly albedo: THREE.Texture;
  readonly normal: THREE.Texture;
  readonly orm: THREE.Texture;
}

export interface TriplanarInstallOptions {
  readonly projection: ResolvedTriplanarProjection;
  readonly top?: TriplanarRoleMaps;
  readonly bottom?: TriplanarRoleMaps;
}

/**
 * 把三向投影采样层装到 MeshStandardMaterial 上（组合已有 onBeforeCompile）。
 * 返回卸载函数：恢复上一份 onBeforeCompile / customProgramCacheKey。
 */
export function installTriplanarShader(
  material: THREE.MeshStandardMaterial,
  options: TriplanarInstallOptions,
): () => void {
  const previousCompile = material.onBeforeCompile;
  const previousKey = material.customProgramCacheKey;
  const { projection, top, bottom } = options;
  const hasTop = !!top;
  const hasBottom = !!bottom;
  const defines = [
    projection.space === "object" ? "#define TRI_OBJECT" : "",
    hasTop ? "#define TRI_ROLE_TOP" : "",
    hasBottom ? "#define TRI_ROLE_BOTTOM" : "",
  ]
    .filter(Boolean)
    .join("\n");
  const key = `${TRIPLANAR_CACHE_PREFIX}:${projection.space}:${hasTop ? "t" : "-"}${hasBottom ? "b" : "-"}`;

  const apply = (shader: THREE.WebGLProgramParametersWithUniforms): void => {
    shader.uniforms["uTriTileMeters"] = { value: projection.tileMeters };
    if (top) {
      shader.uniforms["uTriTopMap"] = { value: top.albedo };
      shader.uniforms["uTriTopNormalMap"] = { value: top.normal };
      shader.uniforms["uTriTopOrmMap"] = { value: top.orm };
    }
    if (bottom) {
      shader.uniforms["uTriBottomMap"] = { value: bottom.albedo };
      shader.uniforms["uTriBottomNormalMap"] = { value: bottom.normal };
      shader.uniforms["uTriBottomOrmMap"] = { value: bottom.orm };
    }

    const vertexDecl = `
varying vec3 vTriPosW;
varying vec3 vTriNormalW;
#ifdef TRI_OBJECT
varying vec3 vTriPosO;
varying vec3 vTriNormalO;
varying vec3 vTriO2Wx;
varying vec3 vTriO2Wy;
varying vec3 vTriO2Wz;
#endif
`;
    shader.vertexShader = shader.vertexShader
      .replace("#include <common>", `#include <common>\n${defines}\n${vertexDecl}`)
      .replace("#include <begin_vertex>", VERTEX_BODY);

    shader.fragmentShader = shader.fragmentShader
      .replace("#include <common>", `#include <common>\n${defines}\n${FRAGMENT_DECLS}`)
      .replace("#include <map_fragment>", FRAGMENT_MAP_BODY)
      .replace("#include <roughnessmap_fragment>", FRAGMENT_ROUGHNESS_BODY)
      .replace("#include <metalnessmap_fragment>", FRAGMENT_METALNESS_BODY)
      .replace("#include <aomap_fragment>", FRAGMENT_AO_BODY)
      .replace("#include <normal_fragment_maps>", FRAGMENT_NORMAL_BODY);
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

/* ───────────────────────── 纹向投影（grain，木纹等方向性表面） ─────────────────────────
 *
 * 与 triplanar 同构的注入面（map / roughness / metalness / ao / normal 五个替换点），
 * 但采样帧不同：纹轴 g 来自顶点属性 `uv1 = (axisCode, sign)`（烘焙端写进 TEXCOORD_1）；
 * - 侧面：T = normalize(g − N·dot(N,g))（沿纹），B = cross(N, T)（横纹），
 *   uv = (dot(p,T)/tileAlong, dot(p,B)/tileAcross)；
 * - 端面（|dot(N,g)| > 0.86）：不建纹向切线，正交基任取，按 `endGrain` 角色贴图混合；
 * - 缺省（几何未带 uv1 → 属性 (0,0)）按竖纹 y+ 处理，不产生 NaN；
 * - object 空间：位置乘回模型各轴米制长度（同 TRI_OBJECT 口径），法线扰动后经物体→世界矩阵变换；
 * - world 空间：纹向固定世界 +Y（"世界竖直生长"场景），位置/法线取世界坐标。
 */

const GRAIN_CACHE_PREFIX = "grain-v1";

/** 仅当材质启用 USE_UV1 时 three 才在顶点前缀声明 `attribute vec2 uv1`；否则由本模块声明。 */
const GRAIN_VERTEX_DECLS = /* glsl */ `
#ifndef USE_UV1
attribute vec2 uv1;
#endif
varying vec3 vGrPosO;
varying vec3 vGrNormalO;
varying vec3 vGrPosW;
varying vec3 vGrNormalW;
varying vec2 vGrAxis;
varying vec3 vGrO2Wx;
varying vec3 vGrO2Wy;
varying vec3 vGrO2Wz;
`;

const GRAIN_VERTEX_BODY = /* glsl */ `
#include <begin_vertex>
{
  mat4 grM = modelMatrix;
  vec3 grLN = objectNormal;
  #ifdef USE_INSTANCING
  grM = grM * instanceMatrix;
  grLN = mat3(instanceMatrix) * grLN;
  #endif
  // 物体空间坐标换成米制：量化 GLB 节点常带 1e-5 量级缩放。
  vec3 grScale = vec3(length(grM[0].xyz), length(grM[1].xyz), length(grM[2].xyz));
  vGrPosO = transformed * grScale;
  vGrNormalO = normalize(objectNormal);
  vGrPosW = (grM * vec4(transformed, 1.0)).xyz;
  vGrNormalW = normalize(mat3(grM) * grLN);
  vGrAxis = uv1.xy;
  vGrO2Wx = grM[0].xyz;
  vGrO2Wy = grM[1].xyz;
  vGrO2Wz = grM[2].xyz;
}
`;

const GRAIN_FRAGMENT_DECLS = /* glsl */ `
varying vec3 vGrPosO;
varying vec3 vGrNormalO;
varying vec3 vGrPosW;
varying vec3 vGrNormalW;
varying vec2 vGrAxis;
varying vec3 vGrO2Wx;
varying vec3 vGrO2Wy;
varying vec3 vGrO2Wz;
uniform float uGrTileAlong;
uniform float uGrTileAcross;
#ifdef GR_ROLE_END
uniform sampler2D uGrEndMap;
uniform sampler2D uGrEndNormalMap;
uniform sampler2D uGrEndOrmMap;
#endif

void grainFrame(vec3 p, vec3 n, vec2 axisSign, out vec2 uv, out vec3 T, out vec3 B, out vec3 N, out float endW) {
  N = normalize(n);
  vec3 g;
#ifdef GR_WORLD
  g = vec3(0.0, 1.0, 0.0);
#else
  // (axisCode, sign)：axisCode 0=x 1=y 2=z；未绑定（(0,0)）按竖纹 y+ 兜底。
  vec2 a = axisSign;
  if (abs(a.y) < 0.5) a = vec2(1.0, 1.0);
  float code = a.x;
  g = vec3(code < 0.5 ? 1.0 : 0.0, (code >= 0.5 && code < 1.5) ? 1.0 : 0.0, code >= 1.5 ? 1.0 : 0.0);
  g *= a.y < 0.0 ? -1.0 : 1.0;
#endif
  endW = smoothstep(0.80, 0.90, abs(dot(N, g)));
  vec3 proj = g - N * dot(N, g);
  if (length(proj) > 0.15) {
    T = normalize(proj);
    B = cross(N, T);
  } else {
    // 端面：正交基任取，只用于端面贴图采样。
    vec3 up = abs(N.y) < 0.9 ? vec3(0.0, 1.0, 0.0) : vec3(1.0, 0.0, 0.0);
    T = normalize(cross(up, N));
    B = cross(N, T);
  }
  uv = vec2(dot(p, T) / max(uGrTileAlong, 1e-4), dot(p, B) / max(uGrTileAcross, 1e-4));
}
`;

const GRAIN_FRAGMENT_MAP_BODY = /* glsl */ `
vec3 grP = vGrPosO;
vec3 grN = normalize(vGrNormalO);
#ifdef GR_WORLD
grP = vGrPosW;
grN = normalize(vGrNormalW);
#endif
vec2 grUv;
vec3 grT;
vec3 grB;
vec3 grNrm;
float grEndW;
grainFrame(grP, grN, vGrAxis, grUv, grT, grB, grNrm, grEndW);
#ifdef AP_VARIATION
grUv = apApplyUv(grUv, vSVar, uApFlip, grT);
#endif

#ifdef USE_MAP
vec4 grAlbedo = texture2D(map, grUv);
#ifdef GR_ROLE_END
grAlbedo = mix(grAlbedo, texture2D(uGrEndMap, grUv), grEndW);
#endif
diffuseColor *= grAlbedo;
#endif
`;

const GRAIN_FRAGMENT_ROUGHNESS_BODY = /* glsl */ `
float roughnessFactor = roughness;
vec4 grOrm = vec4(1.0);
#ifdef USE_ROUGHNESSMAP
grOrm = texture2D(roughnessMap, grUv);
#ifdef GR_ROLE_END
grOrm = mix(grOrm, texture2D(uGrEndOrmMap, grUv), grEndW);
#endif
roughnessFactor *= grOrm.g;
#endif
`;

const GRAIN_FRAGMENT_METALNESS_BODY = /* glsl */ `
float metalnessFactor = metalness;
#ifdef USE_METALNESSMAP
metalnessFactor *= grOrm.b;
#endif
`;

const GRAIN_FRAGMENT_AO_BODY = /* glsl */ `
#ifdef USE_AOMAP
float ambientOcclusion = ( grOrm.r - 1.0 ) * aoMapIntensity + 1.0;
reflectedLight.indirectDiffuse *= ambientOcclusion;
#if defined( USE_CLEARCOAT )
  clearcoatSpecularIndirect *= ambientOcclusion;
#endif
#if defined( USE_SHEEN )
  sheenSpecularIndirect *= ambientOcclusion;
#endif
#if defined( USE_ENVMAP ) && defined( STANDARD )
  float dotNV = saturate( dot( geometryNormal, geometryViewDir ) );
  reflectedLight.indirectSpecular *= computeSpecularOcclusion( dotNV, ambientOcclusion, material.roughness );
#endif
#endif
`;

const GRAIN_FRAGMENT_NORMAL_BODY = /* glsl */ `
#ifdef USE_NORMALMAP
vec3 grMapN = texture2D(normalMap, grUv).xyz * 2.0 - 1.0;
#ifdef GR_ROLE_END
grMapN = mix(grMapN, texture2D(uGrEndNormalMap, grUv).xyz * 2.0 - 1.0, grEndW);
#endif
grMapN.xy *= normalScale;
vec3 grPerturbed = normalize(grT * grMapN.x + grB * grMapN.y + grNrm * grMapN.z);
#ifndef GR_WORLD
mat3 grO2W = mat3(vGrO2Wx, vGrO2Wy, vGrO2Wz);
grPerturbed = normalize(grO2W * grPerturbed);
#endif
#ifdef DOUBLE_SIDED
if (!gl_FrontFacing) grPerturbed = -grPerturbed;
#endif
normal = normalize((viewMatrix * vec4(grPerturbed, 0.0)).xyz);
#endif
`;

export interface GrainInstallOptions {
  readonly projection: ResolvedGrainProjection;
  /** 端面角色贴图（`faceRoles.endGrain` 声明时提供）。 */
  readonly endGrain?: TriplanarRoleMaps;
}

/**
 * 把纹向投影采样层装到 MeshStandardMaterial 上（组合已有 onBeforeCompile）。
 * 返回卸载函数：恢复上一份 onBeforeCompile / customProgramCacheKey。
 */
export function installGrainShader(
  material: THREE.MeshStandardMaterial,
  options: GrainInstallOptions,
): () => void {
  const previousCompile = material.onBeforeCompile;
  const previousKey = material.customProgramCacheKey;
  const { projection, endGrain } = options;
  const [along, across] = projection.tileMeters;
  const hasEnd = !!endGrain;
  const defines = [
    "#define GR_GRAIN",
    projection.space === "world" ? "#define GR_WORLD" : "",
    hasEnd ? "#define GR_ROLE_END" : "",
  ]
    .filter(Boolean)
    .join("\n");
  const key = `${GRAIN_CACHE_PREFIX}:${projection.space}:${hasEnd ? "e" : "-"}`;

  const apply = (shader: THREE.WebGLProgramParametersWithUniforms): void => {
    shader.uniforms["uGrTileAlong"] = { value: along };
    shader.uniforms["uGrTileAcross"] = { value: across };
    if (endGrain) {
      shader.uniforms["uGrEndMap"] = { value: endGrain.albedo };
      shader.uniforms["uGrEndNormalMap"] = { value: endGrain.normal };
      shader.uniforms["uGrEndOrmMap"] = { value: endGrain.orm };
    }
    shader.vertexShader = shader.vertexShader
      .replace("#include <common>", `#include <common>\n${defines}\n${GRAIN_VERTEX_DECLS}`)
      .replace("#include <begin_vertex>", GRAIN_VERTEX_BODY);
    shader.fragmentShader = shader.fragmentShader
      .replace("#include <common>", `#include <common>\n${defines}\n${GRAIN_FRAGMENT_DECLS}`)
      .replace("#include <map_fragment>", GRAIN_FRAGMENT_MAP_BODY)
      .replace("#include <roughnessmap_fragment>", GRAIN_FRAGMENT_ROUGHNESS_BODY)
      .replace("#include <metalnessmap_fragment>", GRAIN_FRAGMENT_METALNESS_BODY)
      .replace("#include <aomap_fragment>", GRAIN_FRAGMENT_AO_BODY)
      .replace("#include <normal_fragment_maps>", GRAIN_FRAGMENT_NORMAL_BODY);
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
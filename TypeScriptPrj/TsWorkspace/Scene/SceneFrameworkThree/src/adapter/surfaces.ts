/**
 * 程序化表面重建：把 .glb 里的 `material.extras.surface` 还原成 THREE 贴图。
 *
 * 为什么需要它：SceneBake 默认 `budget.textures = "none"`，产品文件只带走
 * 预设名 + 参数（几百字节）。贴图在加载时按同一份 `SURFACE_PRESETS` 现场生成，
 * 于是「同配方同视觉」但文件体积小两个数量级。
 *
 * 产物是 DataTexture，不创建 Canvas，Node 里也能测。
 */

import * as THREE from "three";
import { SURFACE_PRESETS, bakeMapPixels, surfaceProfileOf, surfaceSizeFor } from "scene-framework";
import { installMaskShader } from "./maskShader.js";
import {
  installAppearanceShader,
  type AppearanceMacroSpec,
  type AppearanceVariationSpec,
} from "./appearanceShader.js";
import {
  installGrainShader,
  installTriplanarShader,
  resolveProjection,
  type SurfaceProjection,
  type TriplanarRoleMaps,
} from "./triplanar.js";

/** 与 SceneBake 写入 `material.extras.surface` 的字段一一对应。 */
export interface SurfaceExtras {
  readonly preset: string;
  readonly params?: Readonly<Record<string, unknown>>;
  readonly size?: number;
  readonly normalStrength?: number;
  readonly wrapNormals?: boolean;
  readonly procedural?: boolean;
  /** UV 平铺次数（默认 [1,1]）：大面铺小砖时由使用方给，不烘进图案。 */
  readonly repeat?: readonly [number, number];
  /** 各向异性过滤档位（默认 16：掠射角看长墙时不糊）。 */
  readonly anisotropy?: number;
  /**
   * 着色期法线显示倍率（默认 1）。
   *
   * 凹凸强度已经是"烘焙进法线贴图的高度坡度"（`normalStrength`），着色期再乘一遍
   * 等于平方放大：以前 `normalStrength=8` 的货柜实际是 8×8 的坡度，法线被推到接近垂直，
   * 掠射角下就糊成"揉皱的锡纸"。这里默认 1，只有明确想要"更夸张"时才给 >1。
   */
  readonly normalScale?: number;
  /**
   * 画质档（可选）：缺省时用 profile 基准边长；高档按 `SURFACE_SIZE_SCALE` 提分辨率。
   * 仅影响烘焙边长，不新增贴图通道；显式 `size` 优先于本字段。
   */
  readonly quality?: string;
  /**
   * 因子与贴图的合成方式（默认 `"map"`）：
   * - `"map"`：贴图即最终值，着色期把 color 归白、roughness/metalness 置 1（现有行为，兼容）；
   * - `"multiply"`：贴图作为乘子，保留材质自身的 baseColor/roughness/metalness 因子（factor × texture，glTF 语义）。
   * 光学材质或多层合成时用 `"multiply"`，避免粗糙度被二次相乘压成近镜面。
   */
  readonly factorMode?: "map" | "multiply";
  /**
   * 投影采样域：
   * - 缺省/`mode:"uv"`：走原 UV 路径（旧材质字节不变）；
   * - `mode:"triplanar"`：按世界/物体位置与法线的米制投影采样，`repeat` 不再生效，
   *   `tileMeters` 决定一张贴图覆盖的物理边长；`faceRoles` 为顶/底切面提供参数差量贴图；
   * - `mode:"grain"`：方向性表面（木纹）。纹轴取顶点 `uv1 = (axisCode, sign)`（GLB TEXCOORD_1，
   *   烘焙端按零件 AABB 写出）；`tileMeters = [沿纹, 横纹]`；`faceRoles.endGrain` 为端面差量贴图。
   */
  readonly projection?: SurfaceProjection;
  /** 几何遮罩（P2-G）：true = 材质装了 `_GMASK` 消费层（棱角磨白/凹槽积灰/凸起磨光）。 */
  readonly mask?: boolean;
  /** 外观随机（appearance-v1）：声明 = 材质装 appearanceShader，网格带 `_SVAR`（相位/翻转/色调）。 */
  readonly variation?: AppearanceVariationSpec;
  /** 世界空间宏观变化（worldNoise）：声明 = 低频噪声调制 albedo/roughness，独立于 tile 周期。 */
  readonly macro?: AppearanceMacroSpec;
}

export interface SurfaceMaps {
  readonly albedo: THREE.DataTexture;
  readonly normal: THREE.DataTexture;
  readonly orm: THREE.DataTexture;
}

export interface SurfaceTextures extends SurfaceMaps {
  /** 切面角色贴图（仅 projection.faceRoles 声明时生成）；由本对象的 dispose 统一释放。 */
  readonly roles?: {
    readonly top?: SurfaceMaps;
    readonly bottom?: SurfaceMaps;
    /** grain 模式的端面差量贴图。 */
    readonly endGrain?: SurfaceMaps;
  };
  dispose(): void;
}

function createTexture(
  data: Uint8ClampedArray,
  size: number,
  srgb: boolean,
  repeat: readonly [number, number],
  anisotropy: number,
): THREE.DataTexture {
  // DataTexture 的 data 必须是 Uint8Array，Uint8ClampedArray 需显式转换一次。
  const texture = new THREE.DataTexture(new Uint8Array(data.buffer, data.byteOffset, data.byteLength), size, size);
  texture.format = THREE.RGBAFormat;
  texture.type = THREE.UnsignedByteType;
  texture.wrapS = THREE.RepeatWrapping;
  texture.wrapT = THREE.RepeatWrapping;
  // bakeMapPixels 的 V 是「行 0 = 顶部」，与原 CanvasTexture 路径一致；
  // DataTexture 默认 flipY=false，不翻会在 UV 上镜像（corrugated 的搭接缝会跑到箱顶）。
  texture.flipY = true;
  texture.repeat.set(repeat[0], repeat[1]);
  texture.anisotropy = anisotropy;
  texture.magFilter = THREE.LinearFilter;
  texture.minFilter = THREE.LinearMipmapLinearFilter;
  texture.generateMipmaps = true;
  texture.colorSpace = srgb ? THREE.SRGBColorSpace : THREE.NoColorSpace;
  texture.needsUpdate = true;
  return texture;
}

/**
 * 按 surface 声明生成三张贴图。
 *
 * 缺省值一律来自框架的 `SURFACE_PROFILES`，而不是"1 / 128 / 8"这类散落常数：
 * 一份预设的强度、像素边长、各向异性只应该有一个出处，否则产品侧与模型侧各填一套，
 * 同一块钢板在道具和场景里凹凸差三倍（2026-12-09 近景"揉皱的锡纸"就是这么来的）。
 * 显式给了 `size` / `normalStrength` / `anisotropy` 时才覆盖档位。
 */
export function buildSurfaceTextures(surface: SurfaceExtras): SurfaceTextures {
  const factory = SURFACE_PRESETS[surface.preset];
  if (!factory) throw new Error(`未知表面预设: ${surface.preset}`);

  const projection = resolveProjection(surface.projection);
  const profile = surfaceProfileOf(surface.preset);
  const size = surface.size && surface.size >= 16 ? surface.size : surfaceSizeFor(profile, surface.quality);
  // 投影模式下采样坐标已按 tileMeters 计算，贴图自身 repeat 固定 [1,1]；旧 UV 路径保持原 repeat。
  const repeat = projection ? ([1, 1] as const) : (surface.repeat ?? ([1, 1] as const));
  const anisotropy = surface.anisotropy ?? profile.anisotropy;

  const buildMaps = (params: Readonly<Record<string, unknown>>): SurfaceMaps => {
    const pixels = bakeMapPixels(
      size,
      factory(params),
      surface.wrapNormals ?? true,
      surface.normalStrength ?? profile.normalStrength,
    );
    return {
      albedo: createTexture(pixels.albedo, size, true, repeat, anisotropy),
      normal: createTexture(pixels.normal, size, false, repeat, anisotropy),
      orm: createTexture(pixels.orm, size, false, repeat, anisotropy),
    };
  };

  const base = buildMaps(surface.params ?? {});
  const baseParams = surface.params ?? {};
  // triplanar：top/bottom 按世界法线 Y；grain：仅 endGrain（顶/底角色在 grain 下不采样）。
  const topRole = projection?.mode === "triplanar" ? projection.faceRoles?.top : undefined;
  const bottomRole = projection?.mode === "triplanar" ? projection.faceRoles?.bottom : undefined;
  const endRole = projection?.mode === "grain" ? projection.faceRoles?.endGrain : undefined;
  const top = topRole ? buildMaps({ ...baseParams, ...topRole }) : undefined;
  const bottom = bottomRole ? buildMaps({ ...baseParams, ...bottomRole }) : undefined;
  const endGrain = endRole ? buildMaps({ ...baseParams, ...endRole }) : undefined;

  return {
    ...base,
    ...(top || bottom || endGrain
      ? { roles: { ...(top ? { top } : {}), ...(bottom ? { bottom } : {}), ...(endGrain ? { endGrain } : {}) } }
      : {}),
    dispose(): void {
      base.albedo.dispose();
      base.normal.dispose();
      base.orm.dispose();
      if (top) {
        top.albedo.dispose();
        top.normal.dispose();
        top.orm.dispose();
      }
      if (bottom) {
        bottom.albedo.dispose();
        bottom.normal.dispose();
        bottom.orm.dispose();
      }
      if (endGrain) {
        endGrain.albedo.dispose();
        endGrain.normal.dispose();
        endGrain.orm.dispose();
      }
    },
  };
}

/**
 * 把程序化表面装到材质上，返回「还原/卸载」句柄。
 *
 * 幂等：重复调用会先拆掉上一次装的贴图，避免同名材质在两次加载之间泄漏。
 * 传入 cache 时贴图由缓存持有、多个材质共享同一份（卸载句柄不再 dispose 贴图）；
 * 不传 cache 则每次现烘一份、由本句柄负责释放。
 */
export function applyProceduralSurface(
  material: THREE.MeshStandardMaterial,
  surface: SurfaceExtras,
  cache?: SurfaceCache,
): () => void {
  const textures = cache ? cache.get(surface) : buildSurfaceTextures(surface);
  const previous = {
    map: material.map,
    normalMap: material.normalMap,
    normalScale: material.normalScale.clone(),
    roughnessMap: material.roughnessMap,
    metalnessMap: material.metalnessMap,
    roughness: material.roughness,
    metalness: material.metalness,
    aoMap: material.aoMap,
    color: material.color.clone(),
  };

  material.map = textures.albedo;
  material.normalMap = textures.normal;
  // 显示倍率默认 1：强度已经烘进法线图，着色期再乘一遍就是平方放大（见 SurfaceExtras.normalScale）。
  const scale = surface.normalScale ?? 1;
  material.normalScale = new THREE.Vector2(scale, scale);
  // 与 glTF 的通道约定一致：ORM 的 G=roughness、B=metalness、R=AO。
  material.roughnessMap = textures.orm;
  material.metalnessMap = textures.orm;
  material.aoMap = textures.orm;
  const multiply = surface.factorMode === "multiply";
  if (!multiply) {
    // 贴图已经含完整 albedo：材质 color 必须回白，否则 baseColorFactor 会再乘一遍导致
    // 明度压暗、中间调振幅减半（读起来像"新塑料"）。
    material.color.setRGB(1, 1, 1);
    // Three 的 roughness/metalness 是与贴图对应通道相乘的标量系数。
    // SceneBake 把材质粗糙度/金属度写进 roughnessFactor/metalnessFactor，若这里不置 1，
    // 0.93 × 贴图 0.9 会二次相乘，粗糙度整体偏低且动态范围被压掉。
    material.roughness = 1;
    material.metalness = 1;
  }

  const projection = resolveProjection(surface.projection);
  let uninstallTriplanar: (() => void) | null = null;
  if (projection) {
    const toRoleMaps = (maps: SurfaceMaps | undefined): TriplanarRoleMaps | undefined =>
      maps ? { albedo: maps.albedo, normal: maps.normal, orm: maps.orm } : undefined;
    uninstallTriplanar =
      projection.mode === "triplanar"
        ? installTriplanarShader(material, {
            projection,
            top: toRoleMaps(textures.roles?.top),
            bottom: toRoleMaps(textures.roles?.bottom),
          })
        : installGrainShader(material, {
            projection,
            endGrain: toRoleMaps(textures.roles?.endGrain),
          });
  }
  const uninstallMask = surface.mask === true ? installMaskShader(material) : null;
  const uninstallAppearance =
    surface.variation || surface.macro
      ? installAppearanceShader(material, {
          ...(surface.variation ? { variation: surface.variation } : {}),
          ...(surface.macro ? { macro: surface.macro } : {}),
        })
      : null;
  material.needsUpdate = true;

  return () => {
    if (uninstallAppearance) uninstallAppearance();
    if (uninstallMask) uninstallMask();
    if (uninstallTriplanar) uninstallTriplanar();
    material.map = previous.map;
    material.normalMap = previous.normalMap;
    material.normalScale.copy(previous.normalScale);
    material.roughnessMap = previous.roughnessMap;
    material.metalnessMap = previous.metalnessMap;
    material.roughness = previous.roughness;
    material.metalness = previous.metalness;
    material.aoMap = previous.aoMap;
    material.color.copy(previous.color);
    material.needsUpdate = true;
    // 共享缓存里的贴图由缓存统一释放，单个材质卸载时不能顺手 dispose。
    if (!cache) textures.dispose();
  };
}

/** 从 GLTFLoader 塞进 `userData`/`extras` 的对象里取出 surface 声明。 */
export function readSurfaceExtras(extra: unknown): SurfaceExtras | null {
  if (!extra || typeof extra !== "object") return null;
  const surface = (extra as { surface?: unknown }).surface;
  if (!surface || typeof surface !== "object") return null;
  const preset = (surface as { preset?: unknown }).preset;
  if (typeof preset !== "string" || !SURFACE_PRESETS[preset]) return null;
  return surface as SurfaceExtras;
}

/**
 * 表面缓存：同一份声明（preset + 参数 + 尺寸 + 平铺）只烘一次。
 *
 * 为什么需要它：一个场景里同一种表面常被多个材质共用，而 `buildSurfaceTextures`
 * 是逐像素 CPU 烘焙（256px 约 100–250ms）。没有缓存，材质一多启动时间会线性增长。
 * 缓存持有贴图，`dispose()` 统一释放；材质只是引用，不要单独 dispose。
 */
export interface SurfaceCache {
  get(surface: SurfaceExtras): SurfaceTextures;
  dispose(): void;
}

function stableValueKey(value: unknown): unknown {
  if (Array.isArray(value)) return value.map(stableValueKey);
  if (value && typeof value === "object") {
    const rec = value as Record<string, unknown>;
    return Object.keys(rec)
      .sort()
      .map((key) => [key, stableValueKey(rec[key])]);
  }
  return value;
}

/**
 * 表面声明的规范化缓存键（preset + 参数 + 尺寸 + 平铺 + 投影…）。
 * 导出给上层缓存（产品侧 `render/textureCache` 的字节预算 LRU）复用同一套键口径，
 * 避免外面再写一份键函数导致「同声明不同键」。
 */
export function surfaceKey(surface: SurfaceExtras): string {
  const params = surface.params ?? {};
  const names = Object.keys(params).sort();
  return JSON.stringify([
    surface.preset,
    surface.size ?? 0,
    surface.normalStrength ?? 0,
    surface.wrapNormals ?? true,
    surface.repeat ?? [1, 1],
    surface.anisotropy ?? 0,
    surface.normalScale ?? 1,
    surface.quality ?? "",
    surface.factorMode ?? "map",
    stableValueKey(surface.projection ?? null),
    stableValueKey(surface.variation ?? null),
    stableValueKey(surface.macro ?? null),
    names.map((name) => [name, params[name]]),
  ]);
}

export function createSurfaceCache(): SurfaceCache {
  const entries = new Map<string, SurfaceTextures>();
  return {
    get(surface: SurfaceExtras): SurfaceTextures {
      const key = surfaceKey(surface);
      let entry = entries.get(key);
      if (!entry) {
        entry = buildSurfaceTextures(surface);
        entries.set(key, entry);
      }
      return entry;
    },
    dispose(): void {
      for (const entry of entries.values()) entry.dispose();
      entries.clear();
    },
  };
}

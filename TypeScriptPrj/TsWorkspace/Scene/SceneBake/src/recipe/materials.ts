/**
 * 材质声明解析：JSON 材质 → THREE 材质 + 惰性烘焙的表面贴图。
 *
 * glTF 侧只需要「参数 + 三张 PNG」；THREE 材质只是 PropBuilder 的取用载体，
 * 因此两者在同一个记录里成对出现，避免再从材质对象反推参数。
 *
 * 表面图案定义在 scene-framework（`SURFACE_PRESETS`），运行期重建走同一份函数：
 * 产品文件只带走预设名与参数，两端不会各自维护一份图案而悄悄分叉。
 */

import * as THREE from "three";
import {
  type BakedTexture,
  type SurfaceChannelsDecl,
  SURFACE_PRESET_NAMES,
  SURFACE_PRESETS,
  bakeTexture,
  isOpticalSurfacePreset,
  resolveSurface,
  surfaceProfileOf,
  validateGenericMaterial,
} from "scene-framework";
import { SceneBakeError } from "../errors.js";
import { normalizeTextureSize } from "./budget.js";
import { BUILTIN_MATERIALS, lookupMaterial, type MaterialRegistryEntry } from "./materialRegistry.js";
import type {
  MaterialDecl,
  MaterialProceduralTail,
  OpticalDecl,
  SurfaceDecl,
  SurfaceMacroDecl,
  SurfaceProjectionDecl,
  SurfaceVariationDecl,
  Vec3Tuple,
} from "./schema.js";

export { SURFACE_PRESET_NAMES, SURFACE_PRESETS };

export interface SurfaceMeta {
  readonly preset: string;
  readonly params: Readonly<Record<string, unknown>>;
  /** 建议的重生成边长（不内嵌时只作提示，写进 GLB extras）。 */
  readonly size: number;
  readonly normalStrength: number;
  readonly wrapNormals: boolean;
  /** UV 平铺次数；缺省不写字段（下游按 [1,1] 处理）。 */
  readonly repeat?: readonly [number, number];
  /** 投影采样域（triplanar / grain）；缺省不写字段（下游走旧 UV 路径）。 */
  readonly projection?: SurfaceProjectionDecl;
  /** 几何遮罩（P2-G）：true = 该材质桶的几何写 `_GMASK` 顶点属性。 */
  readonly mask?: boolean;
  /** 外观随机（appearance-v1）：声明 = 该材质桶的几何写 `_SVAR` 且装 appearanceShader。 */
  readonly variation?: SurfaceVariationDecl;
  /** 世界空间宏观变化（worldNoise）：声明 = 运行期叠低频噪声调制 albedo/roughness。 */
  readonly macro?: SurfaceMacroDecl;
  readonly mode: "preset" | "layers" | "generic";
  readonly channels: Required<SurfaceChannelsDecl>;
  /** 图层树声明（mode=layers）；程序化模式下随 extras 写回，可往返重建。 */
  readonly layers?: SurfaceDecl["layers"];
  /** 通用材质描述符（mode=generic）；随 extras 写回，可往返重建。 */
  readonly generic?: SurfaceDecl["generic"];
}

export interface BakeMaterial {
  readonly id: string;
  readonly three: THREE.MeshStandardMaterial;
  readonly baseColor: Vec3Tuple;
  readonly roughness: number;
  readonly metalness: number;
  readonly emissive: Vec3Tuple;
  readonly doubleSided: boolean;
  readonly normalStrength: number;
  readonly textureSize: number;
  /** 程序化表面的声明（无 surface 时为 null）；下游可据此在运行期重建图案。 */
  readonly surface: SurfaceMeta | null;
  /** 文档 B 程序化尾段参数（纯数据留痕，不参与渲染取值）。 */
  readonly procedural?: MaterialProceduralTail;
  /** 光学行为声明（optical 维度）；缺省视为不透明 PBR。 */
  readonly optical?: OpticalDecl;
  /** 无 surface 声明、或 `budget.textures="none"` 时返回 null（不产贴图，省体积）。 */
  pixels(): BakedTexture | null;
}

/** 校验并规整投影声明；uv/缺省返回 undefined（不写 extras，保持旧产物字节）。 */
function resolveProjectionMeta(
  projection: SurfaceProjectionDecl | undefined,
  profile: { readonly tileMeters: number | readonly [number, number] },
  hasRepeat: boolean,
): SurfaceProjectionDecl | undefined {
  if (!projection) return undefined;
  const mode = projection.mode ?? "uv";
  if (mode === "uv") return undefined;
  if (mode !== "triplanar" && mode !== "grain") {
    throw new SceneBakeError("recipe/surface-invalid", `surface.projection.mode 非法: ${String(mode)}`);
  }
  const isGrain = mode === "grain";
  if (hasRepeat) {
    throw new SceneBakeError(
      "recipe/surface-invalid",
      `surface.projection.mode=${mode} 时不能再声明 repeat（投影坐标已按 tileMeters 计算）`,
    );
  }
  const space = projection.space ?? (isGrain ? "object" : "world");
  if (space !== "world" && space !== "object") {
    throw new SceneBakeError("recipe/surface-invalid", `surface.projection.space 非法: ${String(space)}`);
  }

  // tileMeters：grain 接受 [沿纹, 横纹]（标量等价 [s, s]），缺省取档位；triplanar 仅标量。
  const rawTile = projection.tileMeters;
  const validTile = (value: unknown): value is number =>
    typeof value === "number" && Number.isFinite(value) && value > 0.02 && value <= 100;
  let tileMeters: number | [number, number];
  if (rawTile === undefined) {
    if (isGrain) {
      const fromProfile = typeof profile.tileMeters === "number" ? profile.tileMeters : profile.tileMeters;
      const along = typeof fromProfile === "number" ? fromProfile : fromProfile[0];
      const across = typeof fromProfile === "number" ? fromProfile : fromProfile[1];
      if (!validTile(along) || !validTile(across)) {
        throw new SceneBakeError("recipe/surface-invalid", `surface.projection.tileMeters 档位非法: ${JSON.stringify(profile.tileMeters)}`);
      }
      tileMeters = [along, across];
    } else {
      const fallback = typeof profile.tileMeters === "number" ? profile.tileMeters : profile.tileMeters[0];
      if (!validTile(fallback)) {
        throw new SceneBakeError("recipe/surface-invalid", `surface.projection.tileMeters 非法: ${String(fallback)}`);
      }
      tileMeters = fallback;
    }
  } else if (Array.isArray(rawTile)) {
    if (!isGrain) {
      throw new SceneBakeError("recipe/surface-invalid", "surface.projection.mode=triplanar 的 tileMeters 仅支持标量");
    }
    if (rawTile.length !== 2 || !validTile(rawTile[0]) || !validTile(rawTile[1])) {
      throw new SceneBakeError("recipe/surface-invalid", `surface.projection.tileMeters 非法: ${JSON.stringify(rawTile)}`);
    }
    tileMeters = [rawTile[0], rawTile[1]];
  } else if (validTile(rawTile)) {
    tileMeters = isGrain ? [rawTile, rawTile] : rawTile;
  } else {
    throw new SceneBakeError("recipe/surface-invalid", `surface.projection.tileMeters 非法: ${String(rawTile)}`);
  }

  // 纹轴：缺省 auto（零件 AABB 最长轴）；仅 grain 模式合法。
  let grainAxis: "auto" | "x" | "y" | "z" | undefined;
  if (projection.grainAxis !== undefined) {
    if (!isGrain) {
      throw new SceneBakeError("recipe/surface-invalid", "surface.projection.grainAxis 仅在 mode=grain 时允许");
    }
    const axis = projection.grainAxis;
    if (axis !== "auto" && axis !== "x" && axis !== "y" && axis !== "z") {
      throw new SceneBakeError("recipe/surface-invalid", `surface.projection.grainAxis 非法: ${String(axis)}`);
    }
    grainAxis = axis;
  }

  if (isGrain) {
    if (projection.upAxis !== undefined || projection.blend !== undefined) {
      throw new SceneBakeError("recipe/surface-invalid", "surface.projection.mode=grain 不支持 upAxis/blend");
    }
  } else {
    const upAxis = projection.upAxis ?? "y";
    if (upAxis !== "y") {
      throw new SceneBakeError("recipe/surface-invalid", `surface.projection.upAxis 目前仅支持 "y": ${String(upAxis)}`);
    }
    const blend = projection.blend ?? "dominant";
    if (blend !== "dominant") {
      throw new SceneBakeError("recipe/surface-invalid", `surface.projection.blend 目前仅支持 "dominant": ${String(blend)}`);
    }
  }

  const allowedRoles = isGrain ? ["top", "bottom", "endGrain"] : ["top", "bottom"];
  let faceRoles: SurfaceProjectionDecl["faceRoles"];
  if (projection.faceRoles !== undefined) {
    const raw = projection.faceRoles as Record<string, unknown>;
    if (!raw || typeof raw !== "object" || Array.isArray(raw)) {
      throw new SceneBakeError("recipe/surface-invalid", "surface.projection.faceRoles 必须是对象");
    }
    const out: { top?: Record<string, unknown>; bottom?: Record<string, unknown>; endGrain?: Record<string, unknown> } = {};
    for (const key of Object.keys(raw)) {
      if (!allowedRoles.includes(key)) {
        throw new SceneBakeError(
          "recipe/surface-invalid",
          `surface.projection.faceRoles 不支持角色 "${key}"${key === "endGrain" ? "（仅 mode=grain 允许）" : ""}`,
        );
      }
      const role = raw[key];
      if (role === undefined) continue;
      if (!role || typeof role !== "object" || Array.isArray(role)) {
        throw new SceneBakeError("recipe/surface-invalid", `surface.projection.faceRoles.${key} 必须是参数对象`);
      }
      const copy = { ...(role as Record<string, unknown>) };
      if (key === "top") out.top = copy;
      else if (key === "bottom") out.bottom = copy;
      else out.endGrain = copy;
    }
    if (Object.keys(out).length > 0) faceRoles = out;
  }
  if (isGrain) {
    return {
      mode: "grain",
      space,
      grainAxis: grainAxis ?? "auto",
      tileMeters,
      ...(faceRoles ? { faceRoles } : {}),
    };
  }
  const upAxis = projection.upAxis ?? "y";
  const blend = projection.blend ?? "dominant";
  return {
    mode: "triplanar",
    space,
    tileMeters: tileMeters as number,
    upAxis,
    blend,
    ...(faceRoles ? { faceRoles } : {}),
  };
}

/** 校验外观随机声明；缺省/关闭返回 undefined（不写 extras，保持旧产物字节）。 */
function resolveVariationMeta(variation: SurfaceVariationDecl | undefined): SurfaceVariationDecl | undefined {
  if (!variation) return undefined;
  if (typeof variation !== "object" || Array.isArray(variation)) {
    throw new SceneBakeError("recipe/surface-invalid", "surface.variation 必须是对象");
  }
  if (variation.enabled === false) return undefined;
  const scope = variation.scope ?? "part";
  if (scope !== "part" && scope !== "face" && scope !== "island" && scope !== "material") {
    throw new SceneBakeError("recipe/surface-invalid", `surface.variation.scope 非法: ${String(scope)}`);
  }
  const readNumber = (value: unknown, fallback: number, max: number, name: string): number => {
    if (value === undefined) return fallback;
    if (typeof value !== "number" || !Number.isFinite(value) || value < 0 || value > max) {
      throw new SceneBakeError("recipe/surface-invalid", `surface.variation.${name} 必须在 0..${max}: ${String(value)}`);
    }
    return value;
  };
  const phaseJitter = readNumber(variation.phaseJitter, 0.5, 1, "phaseJitter");
  if (scope === "material" && phaseJitter > 0) {
    throw new SceneBakeError(
      "recipe/surface-invalid",
      "surface.variation.scope=material 时 phaseJitter 必须为 0（连续面不允许逐件相位）",
    );
  }
  const variants = variation.variants ?? 1;
  if (variants !== 1 && variants !== 2 && variants !== 4) {
    throw new SceneBakeError("recipe/surface-invalid", `surface.variation.variants 仅允许 1|2|4: ${String(variants)}`);
  }
  if (variants > 1) {
    throw new SceneBakeError("recipe/surface-invalid", "surface.variation.variants > 1 需变体集烘焙（P3）支持，当前仅支持 1");
  }
  if (variation.rot90 === true) {
    throw new SceneBakeError("recipe/surface-invalid", "surface.variation.rot90 需法线/切向联动（P3），当前不支持 true");
  }
  return {
    scope,
    phaseJitter,
    flip: variation.flip === true,
    rot90: false,
    variants: 1,
    toneJitter: readNumber(variation.toneJitter, 0.04, 0.2, "toneJitter"),
    roughJitter: readNumber(variation.roughJitter, 0.03, 0.2, "roughJitter"),
  };
}

/** 校验 worldNoise 宏观声明；缺省返回 undefined。 */
function resolveMacroMeta(
  macro: SurfaceMacroDecl | undefined,
  profile: { readonly tileMeters: number | readonly [number, number] },
): SurfaceMacroDecl | undefined {
  if (!macro) return undefined;
  if (typeof macro !== "object" || Array.isArray(macro)) {
    throw new SceneBakeError("recipe/surface-invalid", "surface.macro 必须是对象");
  }
  const source = macro.source ?? "worldNoise";
  if (source !== "worldNoise") {
    throw new SceneBakeError("recipe/surface-invalid", `surface.macro.source 仅支持 worldNoise: ${String(source)}`);
  }
  const tile = typeof profile.tileMeters === "number" ? profile.tileMeters : Math.max(...profile.tileMeters);
  if (typeof macro.meters !== "number" || !Number.isFinite(macro.meters) || macro.meters < tile * 2) {
    throw new SceneBakeError(
      "recipe/surface-invalid",
      `surface.macro.meters 必须 ≥ 2×tileMeters（${tile * 2}m）: ${String(macro.meters)}`,
    );
  }
  const strength = macro.strength ?? 0.1;
  if (!Number.isFinite(strength) || strength < 0 || strength > 0.6) {
    throw new SceneBakeError("recipe/surface-invalid", `surface.macro.strength 必须在 0..0.6: ${String(strength)}`);
  }
  const roughness = macro.roughness ?? 0;
  if (!Number.isFinite(roughness) || roughness < 0 || roughness > 0.3) {
    throw new SceneBakeError("recipe/surface-invalid", `surface.macro.roughness 必须在 0..0.3: ${String(roughness)}`);
  }
  let tint: [number, number, number] | undefined;
  if (macro.tint !== undefined) {
    if (
      !Array.isArray(macro.tint) ||
      macro.tint.length !== 3 ||
      macro.tint.some((v) => typeof v !== "number" || !Number.isFinite(v) || v < 0.5 || v > 1.5)
    ) {
      throw new SceneBakeError("recipe/surface-invalid", `surface.macro.tint 必须是 0.5..1.5 的三元组`);
    }
    tint = [macro.tint[0], macro.tint[1], macro.tint[2]];
  }
  return {
    source,
    meters: macro.meters,
    strength,
    ...(tint ? { tint } : {}),
    ...(roughness > 0 ? { roughness } : {}),
  };
}

/** 校验并解析 surface 声明；产不产像素由调用方（textureMode）决定。 */
function resolveSurfaceMeta(surface: SurfaceDecl, maxTextureSize: number): SurfaceMeta {
  const mode = surface.mode ?? (surface.generic ? "generic" : surface.layers ? "layers" : "preset");

  // 通用描述符结构门禁：层 id 缺失/重复、信号缺算子等在装载期报错，不烘成常数表面。
  if (mode === "generic") {
    const diagnostics = validateGenericMaterial(surface.generic);
    if (diagnostics.length > 0) {
      throw new SceneBakeError("recipe/surface-invalid", `通用材质声明非法：${diagnostics.join("; ")}`, {
        diagnostics,
      });
    }
  }

  const resolveResult = resolveSurface({
    mode,
    preset: surface.preset,
    params: surface.params,
    layers: surface.layers,
    generic: surface.generic,
  });
  if (!resolveResult.ok) {
    throw new SceneBakeError(
      resolveResult.code === "surface/preset-unknown"
        ? "recipe/surface-preset-unknown"
        : "recipe/surface-invalid",
      resolveResult.message ?? "表面解析失败",
      { preset: surface.preset },
    );
  }
  // 缺省烘焙规格只认框架档位表：不同材质各自把 256/1 当默认值写进 GLB extras，
  // 会让"高分辨率烘焙"在运行期重建时被打回 256px、法线强度被钉死在 1。
  const presetName = surface.preset ?? "concrete";
  const profile = surfaceProfileOf(presetName);
  const requested = surface.size ?? Math.min(maxTextureSize, profile.size);
  if (!(Number.isInteger(requested) && requested >= 64)) {
    throw new SceneBakeError("recipe/surface-invalid", `surface.size 非法: ${String(requested)}`);
  }
  let repeat: readonly [number, number] | undefined;
  if (surface.repeat !== undefined) {
    const [ru, rv] = surface.repeat;
    if (
      !Array.isArray(surface.repeat) ||
      surface.repeat.length !== 2 ||
      !Number.isFinite(ru) ||
      !Number.isFinite(rv) ||
      ru <= 0 ||
      rv <= 0
    ) {
      throw new SceneBakeError(
        "recipe/surface-invalid",
        `surface.repeat 非法: ${JSON.stringify(surface.repeat)}`,
      );
    }
    repeat = [ru, rv];
  }
  if (requested > maxTextureSize) {
    throw new SceneBakeError(
      "bake/texture-over-budget",
      `贴图 ${requested}px 超过预算 maxTextureSize=${maxTextureSize}px（降档必须显式改配方）`,
      { requested, maxTextureSize },
    );
  }
  // 光学专用表面（glass_smooth 等）不产 PBR 三件套贴图：通道全关，避免烘出假白贴图。
  const opticalSurface = isOpticalSurfacePreset(presetName);
  const channels: Required<SurfaceChannelsDecl> = opticalSurface
    ? { albedo: false, normal: false, orm: false, depth: false }
    : {
        albedo: surface.channels?.albedo ?? true,
        normal: surface.channels?.normal ?? true,
        orm: surface.channels?.orm ?? true,
        depth: surface.channels?.depth ?? false,
      };
  const projection = resolveProjectionMeta(surface.projection, profile, repeat !== undefined);
  const variation = resolveVariationMeta(surface.variation);
  const macro = resolveMacroMeta(surface.macro, profile);
  return {
    preset: presetName,
    params: surface.params ?? {},
    size: normalizeTextureSize(requested),
    normalStrength: surface.normalStrength ?? profile.normalStrength,
    wrapNormals: surface.wrapNormals ?? true,
    ...(repeat ? { repeat } : {}),
    ...(projection ? { projection } : {}),
    ...(surface.mask === true ? { mask: true } : {}),
    ...(variation ? { variation } : {}),
    ...(macro ? { macro } : {}),
    mode,
    channels,
    layers: surface.layers,
    generic: surface.generic,
  };
}

/** 默认材质：配方未声明 m_default 时注入，保证内置 Props 有确定的取用点。 */
export const DEFAULT_MATERIAL: MaterialDecl = {
  id: "m_default",
  kind: "standard",
  baseColor: BUILTIN_MATERIALS.m_default!.baseColor ?? [0.72, 0.72, 0.74],
  roughness: BUILTIN_MATERIALS.m_default!.roughness ?? 0.55,
  metalness: 0.0,
};

/**
 * 按 id 解析材质声明：优先配方显式声明，再查集中材质库（内置表 + 覆盖表）。
 * 未命中显式报错，不静默造常数表面。
 */
export function resolveMaterialDecl(
  id: string,
  declared: readonly MaterialDecl[],
  library?: readonly MaterialRegistryEntry[],
): MaterialDecl {
  const explicit = declared.find((item) => item.id === id);
  if (explicit) return explicit;
  const lookup = lookupMaterial(id, library);
  if (!lookup.found || !lookup.entry) {
    throw new SceneBakeError("bake/material-missing", `材质未在配方或材质库声明: ${id}`, { id });
  }
  return lookup.entry;
}

export interface ResolvedMaterials {
  readonly items: readonly BakeMaterial[];
  byId(id: string): BakeMaterial;
  readonly ids: readonly string[];
}

export function resolveMaterials(
  decls: readonly MaterialDecl[],
  maxTextureSize: number,
  textureMode: "none" | "embedded" = "none",
  library?: readonly MaterialRegistryEntry[],
): ResolvedMaterials {
  const items: BakeMaterial[] = [];
  const index = new Map<string, BakeMaterial>();

  for (const decl of decls) {
    if (!decl.id || typeof decl.id !== "string") {
      throw new SceneBakeError("recipe/material-invalid", "材质缺少 id");
    }
    if (index.has(decl.id)) {
      throw new SceneBakeError("recipe/material-duplicate", `材质 id 重复: ${decl.id}`, { id: decl.id });
    }
    // 集中库条目可能只给部分字段；缺省因子由内置默认值补齐。
    const lookup = lookupMaterial(decl.id, library);
    const entry = lookup.found ? lookup.entry : undefined;
    const baseColor = decl.baseColor ?? entry?.baseColor ?? [0.72, 0.72, 0.72];
    const roughness = decl.roughness ?? entry?.roughness ?? 0.6;
    const metalness = decl.metalness ?? entry?.metalness ?? 0.0;
    const emissive = decl.emissive ?? entry?.emissive ?? [0, 0, 0];
    const surfaceDecl: SurfaceDecl | undefined = decl.surface ?? entry?.surface;
    if (decl.kind === "unlit") {
      // v1 只支持 standard：unlit 在 glTF 里需要 KHR_materials_unlit 扩展，
      // 静默降级会让「声明 ≠ 产品」，所以显式拒绝。
      throw new SceneBakeError(
        "recipe/material-unsupported",
        `材质 ${decl.id} 声明 unlit：v1 只支持 standard（需要自发光请用 emissive）`,
        { id: decl.id },
      );
    }

    const three = new THREE.MeshStandardMaterial({
      color: new THREE.Color(baseColor[0], baseColor[1], baseColor[2]),
      roughness,
      metalness,
      emissive: new THREE.Color(emissive[0], emissive[1], emissive[2]),
      side: (decl.doubleSided ?? entry?.doubleSided) ? THREE.DoubleSide : THREE.FrontSide,
      // 预览只支持不透明材质；这里显式钉住，避免半透明进入产品文件。
      transparent: false,
      opacity: 1,
    });

    const surface = surfaceDecl ? resolveSurfaceMeta(surfaceDecl, maxTextureSize) : null;
    // 构建期载体：PropBuilder（solidSet）据此判断桶材质是否走纹向投影，需要写 TEXCOORD_1；
    // userData 不参与 GLB 序列化/像素烘焙，产物字节不受影响。
    if (surface) three.userData["surface"] = surface;

    let cached: BakedTexture | null | undefined;
    const pixels = (): BakedTexture | null => {
      if (cached === undefined) {
        if (!surface || textureMode === "none" || isOpticalSurfacePreset(surface.preset)) {
          // 程序化模式：图案留给运行期重建，这里绝不烘像素（省体积，也省 CPU）。
          cached = null;
        } else {
          const resolveResult = resolveSurface({
            mode: surface.mode,
            preset: surface.preset,
            params: surface.params,
            layers: surface.layers,
            generic: surface.generic,
          });
          cached = resolveResult.ok
            ? bakeTexture(
                surface.size,
                resolveResult.fn!,
                surface.wrapNormals,
                surface.normalStrength,
                surface.channels,
              )
            : null;
        }
      }
      return cached;
    };

    const bakeMaterial: BakeMaterial = {
      id: decl.id,
      three,
      baseColor,
      roughness,
      metalness,
      emissive,
      doubleSided: decl.doubleSided ?? false,
      normalStrength: surface?.normalStrength ?? 1,
      textureSize: surface && !isOpticalSurfacePreset(surface.preset) ? surface.size : 0,
      surface,
      procedural: decl.procedural ?? entry?.procedural,
      ...(decl.optical ?? entry?.optical ? { optical: decl.optical ?? entry?.optical } : {}),
      pixels,
    };
    items.push(bakeMaterial);
    index.set(decl.id, bakeMaterial);
  }

  return {
    items,
    ids: items.map((item) => item.id),
    byId(id: string): BakeMaterial {
      const material = index.get(id);
      if (!material) {
        throw new SceneBakeError("bake/material-missing", `材质未在配方中声明: ${id}`, { id });
      }
      return material;
    },
  };
}

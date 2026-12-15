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
  resolveSurface,
  validateGenericMaterial,
} from "scene-framework";
import { SceneBakeError } from "../errors.js";
import { normalizeTextureSize } from "./budget.js";
import { BUILTIN_MATERIALS, lookupMaterial, type MaterialRegistryEntry } from "./materialRegistry.js";
import type { MaterialDecl, MaterialProceduralTail, SurfaceDecl, Vec3Tuple } from "./schema.js";

export { SURFACE_PRESET_NAMES, SURFACE_PRESETS };

export interface SurfaceMeta {
  readonly preset: string;
  readonly params: Readonly<Record<string, unknown>>;
  /** 建议的重生成边长（不内嵌时只作提示，写进 GLB extras）。 */
  readonly size: number;
  readonly normalStrength: number;
  readonly wrapNormals: boolean;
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
  /** 无 surface 声明、或 `budget.textures="none"` 时返回 null（不产贴图，省体积）。 */
  pixels(): BakedTexture | null;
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
  const requested = surface.size ?? maxTextureSize;
  if (!(Number.isInteger(requested) && requested >= 64)) {
    throw new SceneBakeError("recipe/surface-invalid", `surface.size 非法: ${String(requested)}`);
  }
  if (requested > maxTextureSize) {
    throw new SceneBakeError(
      "bake/texture-over-budget",
      `贴图 ${requested}px 超过预算 maxTextureSize=${maxTextureSize}px（降档必须显式改配方）`,
      { requested, maxTextureSize },
    );
  }
  const channels: Required<SurfaceChannelsDecl> = {
    albedo: surface.channels?.albedo ?? true,
    normal: surface.channels?.normal ?? true,
    orm: surface.channels?.orm ?? true,
    depth: surface.channels?.depth ?? false,
  };
  return {
    preset: surface.preset ?? "concrete",
    params: surface.params ?? {},
    size: normalizeTextureSize(requested),
    normalStrength: surface.normalStrength ?? 1,
    wrapNormals: surface.wrapNormals ?? true,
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

    let cached: BakedTexture | null | undefined;
    const pixels = (): BakedTexture | null => {
      if (cached === undefined) {
        if (!surface || textureMode === "none") {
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
      textureSize: surface?.size ?? 0,
      surface,
      procedural: decl.procedural ?? entry?.procedural,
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

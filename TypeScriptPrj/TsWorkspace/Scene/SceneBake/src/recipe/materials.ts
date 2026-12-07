/**
 * 材质声明解析：JSON 材质 → THREE 材质 + 惰性烘焙的表面贴图。
 *
 * glTF 侧只需要「参数 + 三张 PNG」；THREE 材质只是 PropBuilder 的取用载体，
 * 因此两者在同一个记录里成对出现，避免再从材质对象反推参数。
 */

import * as THREE from "three";
import {
  type BakedPixels,
  type SurfaceSample,
  bakeMapPixels,
  clamp01,
  fbm2,
  mixN,
  noise2,
  tileFbm,
} from "scene-framework";
import { SceneBakeError } from "../errors.js";
import { normalizeTextureSize } from "./budget.js";
import type { MaterialDecl, SurfaceDecl, Vec3Tuple } from "./schema.js";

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
  /** 无 surface 声明时返回 null（不产贴图，省体积）。 */
  pixels(): BakedPixels | null;
}

type SurfaceFn = (u: number, v: number) => SurfaceSample;

type PresetFactory = (params: Readonly<Record<string, unknown>>) => SurfaceFn;

function num(params: Readonly<Record<string, unknown>>, key: string, fallback: number): number {
  const value = params[key];
  return typeof value === "number" && Number.isFinite(value) ? value : fallback;
}

function color(params: Readonly<Record<string, unknown>>, key: string, fallback: Vec3Tuple): Vec3Tuple {
  const value = params[key];
  if (Array.isArray(value) && value.length === 3 && value.every((item) => typeof item === "number")) {
    return [value[0] as number, value[1] as number, value[2] as number];
  }
  return fallback;
}

/** 表面预设：全部为纯函数，只依赖 (u,v) 与参数，逐像素可复现。 */
export const SURFACE_PRESETS: Readonly<Record<string, PresetFactory>> = {
  concrete: (params) => {
    const base = color(params, "baseColor", [0.36, 0.36, 0.36]);
    const scale = num(params, "scale", 6);
    const contrast = num(params, "contrast", 1);
    return (u, v) => {
      const grain = tileFbm(u * scale, v * scale, 8, 4);
      const patches = tileFbm(u * 2, v * 2, 2, 3);
      const shade = clamp01(0.78 + 0.22 * mixN(grain, patches, 0.35) * contrast);
      return {
        r: base[0] * shade,
        g: base[1] * shade,
        b: base[2] * shade,
        height: clamp01(0.55 * grain + 0.45 * patches),
        rough: clamp01(0.84 + 0.08 * grain),
        metal: 0,
        ao: clamp01(0.72 + 0.24 * patches),
      };
    };
  },

  brushed_metal: (params) => {
    const base = color(params, "baseColor", [0.62, 0.64, 0.66]);
    const stretch = num(params, "aniso", 18);
    return (u, v) => {
      // 横向拉长：u 低频、v 高频 → 拉丝。
      const streak = tileFbm(u * 1.5, v * stretch, 4, 3);
      const macro = tileFbm(u * 3, v * 3, 3, 2);
      const shade = clamp01(0.86 + 0.14 * streak);
      return {
        r: base[0] * shade + 0.04 * macro,
        g: base[1] * shade + 0.04 * macro,
        b: base[2] * shade + 0.05 * macro,
        height: clamp01(0.7 * streak + 0.3 * macro),
        rough: clamp01(0.26 + 0.14 * streak),
        metal: 1,
        ao: clamp01(0.8 + 0.15 * macro),
      };
    };
  },

  wood: (params) => {
    const base = color(params, "baseColor", [0.42, 0.28, 0.16]);
    const rings = num(params, "rings", 6);
    return (u, v) => {
      const warp = tileFbm(u * 2, v * 4, 2, 3);
      const fine = tileFbm(u * 24, v * 6, 24, 3);
      const ring = 0.5 + 0.5 * Math.sin((warp * rings + fine * 0.25) * Math.PI * 2);
      const shade = clamp01(0.55 + 0.45 * ring) * (0.85 + 0.15 * fine);
      return {
        r: base[0] * shade,
        g: base[1] * shade,
        b: base[2] * shade,
        height: clamp01(0.6 * ring + 0.4 * fine),
        rough: clamp01(0.52 + 0.12 * fine),
        metal: 0,
        ao: clamp01(0.85 + 0.12 * fine),
      };
    };
  },

  fabric: (params) => {
    const base = color(params, "baseColor", [0.22, 0.24, 0.28]);
    const weave = num(params, "weave", 40);
    return (u, v) => {
      const wu = noise2(u * weave, v * weave * 0.6);
      const wv = noise2(u * weave * 0.6, v * weave);
      const fuzz = fbm2(u * 12, v * 12, 3);
      const shade = clamp01(0.8 + 0.2 * ((wu + wv) * 0.5));
      return {
        r: base[0] * shade,
        g: base[1] * shade,
        b: base[2] * shade,
        height: clamp01(0.45 * wu + 0.45 * wv + 0.1 * fuzz),
        rough: clamp01(0.9 + 0.05 * fuzz),
        metal: 0,
        ao: clamp01(0.86 + 0.1 * fuzz),
      };
    };
  },
};

export const SURFACE_PRESET_NAMES: readonly string[] = Object.keys(SURFACE_PRESETS).sort();

function resolveSurface(
  surface: SurfaceDecl,
  maxTextureSize: number,
): { pixels: BakedPixels; size: number; normalStrength: number } {
  const factory = SURFACE_PRESETS[surface.preset];
  if (!factory) {
    throw new SceneBakeError(
      "recipe/surface-preset-unknown",
      `未知表面预设: ${surface.preset}（可用: ${SURFACE_PRESET_NAMES.join(", ")}）`,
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
  const size = normalizeTextureSize(requested);
  const normalStrength = surface.normalStrength ?? 1;
  const wrapNormals = surface.wrapNormals ?? true;
  const sample = factory(surface.params ?? {});
  return {
    pixels: bakeMapPixels(size, sample, wrapNormals, normalStrength),
    size,
    normalStrength,
  };
}

/** 默认材质：配方未声明 m_default 时注入，保证内置 Props 有确定的取用点。 */
export const DEFAULT_MATERIAL: MaterialDecl = {
  id: "m_default",
  kind: "standard",
  baseColor: [0.72, 0.72, 0.74],
  roughness: 0.55,
  metalness: 0.0,
};

export interface ResolvedMaterials {
  readonly items: readonly BakeMaterial[];
  byId(id: string): BakeMaterial;
  readonly ids: readonly string[];
}

export function resolveMaterials(
  decls: readonly MaterialDecl[],
  maxTextureSize: number,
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
    const baseColor = decl.baseColor ?? [0.72, 0.72, 0.72];
    const roughness = decl.roughness ?? 0.6;
    const metalness = decl.metalness ?? 0.0;
    const emissive = decl.emissive ?? [0, 0, 0];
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
      side: decl.doubleSided ? THREE.DoubleSide : THREE.FrontSide,
      // 预览只支持不透明材质；这里显式钉住，避免半透明进入产品文件。
      transparent: false,
      opacity: 1,
    });

    let cached: BakedPixels | null | undefined;
    const pixels = (): BakedPixels | null => {
      if (cached === undefined) {
        cached = decl.surface ? resolveSurface(decl.surface, maxTextureSize).pixels : null;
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
      normalStrength: decl.surface?.normalStrength ?? 1,
      textureSize: decl.surface ? normalizeTextureSize(decl.surface.size ?? maxTextureSize) : 0,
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

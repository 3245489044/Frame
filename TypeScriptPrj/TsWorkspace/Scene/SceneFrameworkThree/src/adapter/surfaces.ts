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
import { SURFACE_PRESETS, bakeMapPixels } from "scene-framework";

/** 与 SceneBake 写入 `material.extras.surface` 的字段一一对应。 */
export interface SurfaceExtras {
  readonly preset: string;
  readonly params?: Readonly<Record<string, unknown>>;
  readonly size?: number;
  readonly normalStrength?: number;
  readonly wrapNormals?: boolean;
  readonly procedural?: boolean;
}

export interface SurfaceTextures {
  readonly albedo: THREE.DataTexture;
  readonly normal: THREE.DataTexture;
  readonly orm: THREE.DataTexture;
  dispose(): void;
}

const DEFAULT_SIZE = 128;

function createTexture(data: Uint8ClampedArray, size: number, srgb: boolean): THREE.DataTexture {
  // DataTexture 的 data 必须是 Uint8Array，Uint8ClampedArray 需显式转换一次。
  const texture = new THREE.DataTexture(new Uint8Array(data.buffer, data.byteOffset, data.byteLength), size, size);
  texture.format = THREE.RGBAFormat;
  texture.type = THREE.UnsignedByteType;
  texture.wrapS = THREE.RepeatWrapping;
  texture.wrapT = THREE.RepeatWrapping;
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
 * `size` 缺省 128：这是「够看」的档位，与产品文件里内嵌贴图的默认档位无关——
 * 反正图片不进文件，运行期多开几档不增加字节，只增加一次生成耗时。
 */
export function buildSurfaceTextures(surface: SurfaceExtras): SurfaceTextures {
  const factory = SURFACE_PRESETS[surface.preset];
  if (!factory) throw new Error(`未知表面预设: ${surface.preset}`);

  const size = surface.size && surface.size >= 16 ? surface.size : DEFAULT_SIZE;
  const pixels = bakeMapPixels(
    size,
    factory(surface.params ?? {}),
    surface.wrapNormals ?? true,
    surface.normalStrength ?? 1,
  );

  return {
    albedo: createTexture(pixels.albedo, size, true),
    normal: createTexture(pixels.normal, size, false),
    orm: createTexture(pixels.orm, size, false),
    dispose(): void {
      this.albedo.dispose();
      this.normal.dispose();
      this.orm.dispose();
    },
  };
}

/**
 * 把程序化表面装到材质上，返回「还原/卸载」句柄。
 *
 * 幂等：重复调用会先拆掉上一次装的贴图，避免同名材质在两次加载之间泄漏。
 */
export function applyProceduralSurface(
  material: THREE.MeshStandardMaterial,
  surface: SurfaceExtras,
): () => void {
  const textures = buildSurfaceTextures(surface);
  const previous = {
    map: material.map,
    normalMap: material.normalMap,
    normalScale: material.normalScale.clone(),
    roughnessMap: material.roughnessMap,
    metalnessMap: material.metalnessMap,
    aoMap: material.aoMap,
  };

  material.map = textures.albedo;
  material.normalMap = textures.normal;
  material.normalScale = new THREE.Vector2(surface.normalStrength ?? 1, surface.normalStrength ?? 1);
  // 与 glTF 的通道约定一致：ORM 的 G=roughness、B=metalness、R=AO。
  material.roughnessMap = textures.orm;
  material.metalnessMap = textures.orm;
  material.aoMap = textures.orm;
  material.needsUpdate = true;

  return () => {
    material.map = previous.map;
    material.normalMap = previous.normalMap;
    material.normalScale.copy(previous.normalScale);
    material.roughnessMap = previous.roughnessMap;
    material.metalnessMap = previous.metalnessMap;
    material.aoMap = previous.aoMap;
    material.needsUpdate = true;
    textures.dispose();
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

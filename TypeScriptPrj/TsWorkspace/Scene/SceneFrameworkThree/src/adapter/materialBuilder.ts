/**
 * 运行时材质构建器注册表：按 `optical.class` 把 GLB / 声明解析出的光学描述符
 * 构建成对应的 THREE 材质，并把渲染策略（能力位）写入 `material.userData.renderPolicy`。
 *
 * 为什么要这张表：以前"玻璃"散落在产品层的 `new MeshPhysicalMaterial` / 透明特判里；
 * 这里把「类 → 引擎材质 + 透明/深度写/投影/合批/排序」收敛成一张默认表
 * （`OPTICAL_CLASS_DEFAULTS`），`optical.render` 只写与默认值的差。
 * 旧材质没有 `optical` 时走 `opaque` 缺省，行为与原来完全一致。
 */

import * as THREE from "three";
import { recordShaderVariantUse } from "./shaderVariants.js";

export type OpticalClass = "opaque" | "coated" | "translucent" | "transmissive" | "emissive" | "cutout";
export type RenderSort = "opaque" | "transparent" | "transmissive";

export const OPTICAL_CLASSES: readonly OpticalClass[] = [
  "opaque",
  "coated",
  "translucent",
  "transmissive",
  "emissive",
  "cutout",
];

/** 材质携带的渲染策略（能力位）；写入 `material.userData.renderPolicy`。 */
export interface RenderPolicy {
  readonly opticalClass: OpticalClass;
  readonly transparent: boolean;
  readonly depthWrite: boolean;
  readonly castShadow: boolean;
  readonly receiveShadow: boolean;
  readonly batchable: boolean;
  readonly sort: RenderSort;
  readonly renderOrder: number;
}

export interface OpticalGradientExtras {
  readonly axis?: "world-y" | "local-y" | "uv-v";
  readonly top?: readonly [number, number, number];
  readonly bottom?: readonly [number, number, number];
}

export interface OpticalReflectionExtras {
  readonly env?: number;
  readonly clearcoat?: number;
  readonly clearcoatRoughness?: number;
  readonly gradient?: OpticalGradientExtras;
}

export interface OpticalTransmissiveExtras {
  readonly ior?: number;
  readonly transmission?: number;
  readonly thicknessMeters?: number;
  readonly attenuationColor?: readonly [number, number, number];
  readonly attenuationDistanceMeters?: number;
}

export interface OpticalExtras {
  readonly class?: string;
  readonly reflection?: OpticalReflectionExtras;
  readonly transmissive?: OpticalTransmissiveExtras;
  readonly translucent?: { readonly opacity?: number };
  readonly emissiveIntensity?: number;
  readonly render?: {
    readonly transparent?: boolean;
    readonly depthWrite?: boolean;
    readonly castShadow?: boolean;
    readonly receiveShadow?: boolean;
    readonly side?: "front" | "back" | "double";
    readonly batchable?: boolean;
    readonly sort?: RenderSort;
    readonly alphaTest?: number;
    readonly renderOrder?: number;
  };
  readonly tiers?: { readonly near?: string; readonly far?: string; readonly nearMeters?: number };
}

export type ClassPolicyOverrides = Partial<Record<OpticalClass, Partial<RenderPolicy>>>;

export interface MaterialBuildContext {
  readonly env?: THREE.Texture | null;
  readonly quality?: string;
  readonly classDefaults?: ClassPolicyOverrides;
}

export interface BuiltMaterial {
  readonly material: THREE.Material;
  readonly policy: RenderPolicy;
}

export type MaterialBuilder = (
  source: THREE.MeshStandardMaterial | null,
  extras: OpticalExtras,
  ctx: MaterialBuildContext,
) => BuiltMaterial;

/** 光学类默认表（唯一出处）：render 声明只覆盖其中字段。 */
export const OPTICAL_CLASS_DEFAULTS: Readonly<Record<OpticalClass, RenderPolicy>> = {
  opaque: {
    opticalClass: "opaque",
    transparent: false,
    depthWrite: true,
    castShadow: true,
    receiveShadow: true,
    batchable: true,
    sort: "opaque",
    renderOrder: 0,
  },
  coated: {
    opticalClass: "coated",
    transparent: false,
    depthWrite: true,
    castShadow: false,
    receiveShadow: true,
    batchable: true,
    sort: "opaque",
    renderOrder: 0,
  },
  translucent: {
    opticalClass: "translucent",
    transparent: true,
    depthWrite: false,
    castShadow: false,
    receiveShadow: true,
    batchable: false,
    sort: "transparent",
    renderOrder: 10,
  },
  transmissive: {
    opticalClass: "transmissive",
    transparent: false,
    depthWrite: true,
    castShadow: false,
    receiveShadow: true,
    batchable: true,
    sort: "transmissive",
    renderOrder: 0,
  },
  emissive: {
    opticalClass: "emissive",
    transparent: false,
    depthWrite: true,
    castShadow: false,
    receiveShadow: true,
    batchable: true,
    sort: "opaque",
    renderOrder: 0,
  },
  cutout: {
    opticalClass: "cutout",
    transparent: false,
    depthWrite: true,
    castShadow: true,
    receiveShadow: true,
    batchable: true,
    sort: "opaque",
    renderOrder: 0,
  },
};

export function isOpticalClass(value: unknown): value is OpticalClass {
  return typeof value === "string" && (OPTICAL_CLASSES as readonly string[]).includes(value);
}

function classOf(value: unknown): OpticalClass {
  return isOpticalClass(value) ? value : "opaque";
}

/** 由光学声明 + 类默认 + 注入覆写求渲染策略；`render` 字段是声明差值。 */
export function resolveRenderPolicy(optical: OpticalExtras | null | undefined, overrides?: ClassPolicyOverrides): RenderPolicy {
  const cls = classOf(optical?.class);
  const base: RenderPolicy = { ...OPTICAL_CLASS_DEFAULTS[cls], ...(overrides?.[cls] ?? {}) };
  const render = optical?.render;
  if (!render) return { ...base, opticalClass: cls };
  return {
    ...base,
    opticalClass: cls,
    transparent: render.transparent ?? base.transparent,
    depthWrite: render.depthWrite ?? base.depthWrite,
    castShadow: render.castShadow ?? base.castShadow,
    receiveShadow: render.receiveShadow ?? base.receiveShadow,
    batchable: render.batchable ?? base.batchable,
    sort: render.sort ?? base.sort,
    renderOrder: render.renderOrder ?? base.renderOrder,
  };
}

/** 从 GLB/userData 的 extras 里读光学声明；未声明返回 null（= 旧材质）。 */
export function readOpticalExtras(extra: unknown): OpticalExtras | null {
  if (!extra || typeof extra !== "object") return null;
  const holder = extra as { optical?: unknown; extras?: { optical?: unknown } };
  const raw = holder.optical ?? holder.extras?.optical;
  if (!raw || typeof raw !== "object") return null;
  const cls = (raw as { class?: unknown }).class;
  if (!isOpticalClass(cls)) return null;
  return raw as OpticalExtras;
}

/** 读材质的渲染策略；旧材质（无 userData.renderPolicy）按原布尔口径回落。 */
export function renderPolicyOf(material: THREE.Material): RenderPolicy {
  const stored = (material.userData as { renderPolicy?: unknown } | undefined)?.renderPolicy;
  if (stored && typeof stored === "object" && isOpticalClass((stored as RenderPolicy).opticalClass)) {
    return stored as RenderPolicy;
  }
  return {
    ...OPTICAL_CLASS_DEFAULTS.opaque,
    transparent: material.transparent === true,
    depthWrite: material.depthWrite !== false,
    batchable: material.transparent !== true,
    sort: material.transparent === true ? "transparent" : "opaque",
    renderOrder: 0,
  };
}

function sideOf(extras: OpticalExtras, source: THREE.Material | null): THREE.Side {
  const side = extras.render?.side;
  if (side === "front") return THREE.FrontSide;
  if (side === "back") return THREE.BackSide;
  if (side === "double") return THREE.DoubleSide;
  return source ? source.side : THREE.FrontSide;
}

function copyStandardMaps(target: THREE.MeshStandardMaterial, source: THREE.MeshStandardMaterial | null): void {
  if (!source) return;
  target.map = source.map;
  target.normalMap = source.normalMap;
  target.normalScale.copy(source.normalScale);
  target.roughnessMap = source.roughnessMap;
  target.metalnessMap = source.metalnessMap;
  target.aoMap = source.aoMap;
  target.emissiveMap = source.emissiveMap;
  target.alphaMap = source.alphaMap;
  target.vertexColors = source.vertexColors;
  target.flatShading = source.flatShading;
  target.roughness = source.roughness;
  target.metalness = source.metalness;
  target.color.copy(source.color);
  target.emissive.copy(source.emissive);
  target.emissiveIntensity = source.emissiveIntensity;
}

function withEnv<T extends THREE.MeshStandardMaterial>(material: T, ctx: MaterialBuildContext): T {
  if (ctx.env && !material.envMap) material.envMap = ctx.env;
  return material;
}

const GRADIENT_KEY = "optical-gradient-v1";

/** 反射梯度：按世界/局部法线 y（或 uv-v 近似为法线 y）在 top/bottom 两色间插值，乘到出射光。 */
function applyReflectionGradient(material: THREE.Material, gradient: OpticalGradientExtras | undefined): void {
  if (!gradient) return;
  const top = new THREE.Color().setRGB(...(gradient.top ?? [1, 1, 1]));
  const bottom = new THREE.Color().setRGB(...(gradient.bottom ?? [0.2, 0.22, 0.25]));
  const uniforms = {
    uOptGradTop: { value: top },
    uOptGradBottom: { value: bottom },
    uOptGradAxis: { value: gradient.axis === "uv-v" ? 2 : gradient.axis === "local-y" ? 1 : 0 },
  };
  const previousCompile = material.onBeforeCompile;
  material.onBeforeCompile = (shader, renderer) => {
    if (previousCompile) previousCompile.call(material, shader, renderer);
    Object.assign(shader.uniforms, uniforms);
    shader.vertexShader = shader.vertexShader
      .replace("#include <common>", "#include <common>\nvarying vec3 vOptGradNw;\nvarying vec3 vOptGradNl;")
      .replace(
        "#include <begin_vertex>",
        `#include <begin_vertex>
        {
          vec3 optN = objectNormal;
          #ifdef USE_INSTANCING
            optN = mat3(instanceMatrix) * optN;
          #endif
          vOptGradNl = normalize(optN);
          vOptGradNw = normalize(mat3(modelMatrix) * vOptGradNl);
        }`,
      );
    shader.fragmentShader = shader.fragmentShader
      .replace(
        "#include <common>",
        "#include <common>\nvarying vec3 vOptGradNw;\nvarying vec3 vOptGradNl;\nuniform vec3 uOptGradTop;\nuniform vec3 uOptGradBottom;\nuniform float uOptGradAxis;",
      )
      .replace(
        "#include <opaque_fragment>",
        `{
          vec3 optN = uOptGradAxis < 0.5 ? normalize(vOptGradNw) : normalize(vOptGradNl);
          float optT = smoothstep(-0.35, 0.75, optN.y);
          outgoingLight *= mix(uOptGradBottom, uOptGradTop, optT);
        }
        #include <opaque_fragment>`,
      );
  };
  material.customProgramCacheKey = () => GRADIENT_KEY;
  material.userData.opticalGradient = gradient;
  material.needsUpdate = true;
}

// ─── 六类构建器 ────────────────────────────────────────────────

const opaqueBuilder: MaterialBuilder = (source, extras, ctx) => {
  const policy = resolveRenderPolicy({ ...extras, class: "opaque" }, ctx.classDefaults);
  const material = source ?? new THREE.MeshStandardMaterial();
  return { material, policy };
};

const coatedBuilder: MaterialBuilder = (source, extras, ctx) => {
  const policy = resolveRenderPolicy({ ...extras, class: "coated" }, ctx.classDefaults);
  const reflection = extras.reflection ?? {};
  const material = new THREE.MeshPhysicalMaterial({
    color: source ? source.color.clone() : new THREE.Color(1, 1, 1),
    roughness: source?.roughness ?? 0.08,
    metalness: source?.metalness ?? 0,
    clearcoat: reflection.clearcoat ?? 1,
    clearcoatRoughness: reflection.clearcoatRoughness ?? 0.03,
    envMapIntensity: reflection.env ?? 1,
    transparent: policy.transparent,
    depthWrite: policy.depthWrite,
    side: sideOf(extras, source),
  });
  if (source) copyStandardMaps(material, source);
  material.transparent = policy.transparent;
  material.depthWrite = policy.depthWrite;
  material.name = source?.name ?? "";
  withEnv(material, ctx);
  applyReflectionGradient(material, reflection.gradient);
  return { material, policy };
};

const transmissiveBuilder: MaterialBuilder = (source, extras, ctx) => {
  const policy = resolveRenderPolicy({ ...extras, class: "transmissive" }, ctx.classDefaults);
  const reflection = extras.reflection ?? {};
  const t = extras.transmissive ?? {};
  const material = new THREE.MeshPhysicalMaterial({
    color: source ? source.color.clone() : new THREE.Color(1, 1, 1),
    roughness: source?.roughness ?? 0.05,
    metalness: source?.metalness ?? 0,
    clearcoat: reflection.clearcoat ?? 1,
    clearcoatRoughness: reflection.clearcoatRoughness ?? 0.02,
    envMapIntensity: reflection.env ?? 1,
    transmission: t.transmission ?? 0.85,
    ior: t.ior ?? 1.5,
    thickness: t.thicknessMeters ?? 0.02,
    transparent: policy.transparent,
    depthWrite: policy.depthWrite,
    side: sideOf(extras, source),
  });
  if (t.attenuationColor) {
    material.attenuationColor = new THREE.Color().setRGB(...t.attenuationColor);
    material.attenuationDistance = t.attenuationDistanceMeters ?? Infinity;
  }
  copyStandardMaps(material, source);
  material.transparent = policy.transparent;
  material.depthWrite = policy.depthWrite;
  material.name = source?.name ?? "";
  withEnv(material, ctx);
  applyReflectionGradient(material, reflection.gradient);
  return { material, policy };
};

const translucentBuilder: MaterialBuilder = (source, extras, ctx) => {
  const policy = resolveRenderPolicy({ ...extras, class: "translucent" }, ctx.classDefaults);
  const material = source ? source.clone() : new THREE.MeshStandardMaterial();
  material.transparent = policy.transparent;
  material.depthWrite = policy.depthWrite;
  material.opacity = extras.translucent?.opacity ?? material.opacity ?? 0.35;
  material.side = sideOf(extras, source);
  material.name = source?.name ?? "";
  withEnv(material, ctx);
  return { material, policy };
};

const emissiveBuilder: MaterialBuilder = (source, extras, ctx) => {
  const policy = resolveRenderPolicy({ ...extras, class: "emissive" }, ctx.classDefaults);
  const material = source ? source.clone() : new THREE.MeshStandardMaterial();
  material.transparent = policy.transparent;
  material.depthWrite = policy.depthWrite;
  material.emissiveIntensity = extras.emissiveIntensity ?? material.emissiveIntensity ?? 1;
  material.side = sideOf(extras, source);
  material.name = source?.name ?? "";
  withEnv(material, ctx);
  return { material, policy };
};

const cutoutBuilder: MaterialBuilder = (source, extras, ctx) => {
  const policy = resolveRenderPolicy({ ...extras, class: "cutout" }, ctx.classDefaults);
  const material = source ? source.clone() : new THREE.MeshStandardMaterial();
  material.transparent = false;
  material.depthWrite = policy.depthWrite;
  material.alphaTest = extras.render?.alphaTest ?? 0.5;
  material.side = sideOf(extras, source);
  material.name = source?.name ?? "";
  withEnv(material, ctx);
  return { material, policy };
};

const builders: Record<OpticalClass, MaterialBuilder> = {
  opaque: opaqueBuilder,
  coated: coatedBuilder,
  translucent: translucentBuilder,
  transmissive: transmissiveBuilder,
  emissive: emissiveBuilder,
  cutout: cutoutBuilder,
};

export const MATERIAL_BUILDERS: Readonly<Record<OpticalClass, MaterialBuilder>> = builders;

function annotate(material: THREE.Material, policy: RenderPolicy, extras: OpticalExtras): void {
  material.userData.renderPolicy = policy;
  material.userData.opticalClass = policy.opticalClass;
  if (extras.tiers) material.userData.opticalTiers = extras.tiers;
}

// ─── tier 切换（near / far 预生成变体）─────────────────────────

interface OpticalTierState {
  readonly near: BuiltMaterial;
  readonly far: BuiltMaterial;
  readonly nearMeters: number;
}

const tierStates = new WeakMap<THREE.Material, OpticalTierState>();

export interface OpticalTierOptions {
  readonly distanceMeters?: number;
  readonly quality?: string;
}

function pickTier(state: OpticalTierState, options: OpticalTierOptions): BuiltMaterial {
  const quality = options.quality?.toLowerCase();
  if (quality === "high" || quality === "ultra") return state.near;
  if (quality === "low" || quality === "medium") return state.far;
  if (typeof options.distanceMeters === "number") {
    return options.distanceMeters <= state.nearMeters ? state.near : state.far;
  }
  return state.far;
}

function buildOne(cls: OpticalClass, source: THREE.MeshStandardMaterial | null, extras: OpticalExtras, ctx: MaterialBuildContext): BuiltMaterial {
  const built = builders[cls](source, { ...extras, class: cls }, ctx);
  annotate(built.material, built.policy, extras);
  // 变体治理旁路：记录「构建期用到的 define 组合」，供预热清单扫描对照（不改变材质行为）。
  recordShaderVariantUse(built.material);
  return built;
}

/**
 * 入口：按 `optical.class` 构建材质；声明了 `tiers` 时以 far 类为主材质并预生成 near 变体，
 * 通过 `applyOpticalTier` 在两者间切换。旧材质（无 optical）直接返回源材质并补默认策略。
 */
export function buildOpticalMaterial(
  source: THREE.MeshStandardMaterial | null,
  optical: OpticalExtras | null | undefined,
  ctx: MaterialBuildContext = {},
): BuiltMaterial {
  const extras: OpticalExtras = optical ?? { class: "opaque" };
  const cls = classOf(extras.class);
  const tiers = extras.tiers;
  if (!tiers) {
    if (cls === "opaque" && source) {
      const policy = resolveRenderPolicy({ ...extras, class: "opaque" }, ctx.classDefaults);
      annotate(source, policy, extras);
      recordShaderVariantUse(source);
      return { material: source, policy };
    }
    const built = buildOne(cls, source, extras, ctx);
    return built;
  }
  const farCls = classOf(tiers.far ?? cls);
  const nearCls = classOf(tiers.near ?? cls);
  const far = buildOne(farCls, source, extras, ctx);
  const near = buildOne(nearCls, source, extras, ctx);
  const state: OpticalTierState = { near, far, nearMeters: tiers.nearMeters ?? 12 };
  tierStates.set(far.material, state);
  tierStates.set(near.material, state);
  far.material.userData.opticalTier = "far";
  near.material.userData.opticalTier = "near";
  return far;
}

/** 某材质因 tiers 预生成的伴生变体（供资产库登记所有权/释放）。 */
export function opticalTierVariants(material: THREE.Material): THREE.Material[] {
  const state = tierStates.get(material);
  if (!state) return [];
  return [state.near.material, state.far.material].filter((entry) => entry !== material);
}

/**
 * 通用 tier 切换：传 Object3D 时遍历子树替换网格材质并同步投影/排序；
 * 传材质时返回应切换到的变体（无 tiers 时原样返回）。
 */
export function applyOpticalTier(
  target: THREE.Material | THREE.Object3D,
  options: OpticalTierOptions = {},
): THREE.Material | null {
  if ((target as THREE.Material).isMaterial === true) {
    const material = target as THREE.Material;
    const state = tierStates.get(material);
    if (!state) return material;
    return pickTier(state, options).material;
  }
  (target as THREE.Object3D).traverse((object) => {
    const mesh = object as THREE.Mesh;
    if (!mesh.isMesh || Array.isArray(mesh.material)) return;
    const current = mesh.material as THREE.Material;
    const state = tierStates.get(current);
    if (!state) return;
    const chosen = pickTier(state, options);
    mesh.material = chosen.material;
    mesh.castShadow = chosen.policy.castShadow;
    mesh.receiveShadow = chosen.policy.receiveShadow;
    mesh.renderOrder = chosen.policy.renderOrder;
  });
  return null;
}

/** 读取材质当前渲染策略的中文语义（审计/调试用）：返回 null 表示树里没有材质。 */
export function policyOfObject(object: THREE.Object3D): RenderPolicy | null {
  let result: RenderPolicy | null = null;
  object.traverse((child) => {
    if (result) return;
    const mesh = child as THREE.Mesh;
    if (!mesh.isMesh || Array.isArray(mesh.material)) return;
    result = renderPolicyOf(mesh.material as THREE.Material);
  });
  return result;
}
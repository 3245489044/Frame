/**
 * SceneBake 几何适配入口。
 *
 * 分层约定：
 * - 基础原语（盒/柱/球/圆环）的几何来源由 three-render-kit 的统一 GeometryFactory
 *   登记，离线烘焙与运行时装配共用同一份实现；产品层可通过 `registerInline` 追加。
 * - 本管线特有的造型（带 bulge 的 Minkowski 圆角盒、端部圆角柱、lathe、sweep）
 *   以及表面后处理（ripple 位移、成壳、分片甲）保留在 geometry.ts / surface.ts。
 *
 * 接入方式：props.ts 的各 kind 先尝试统一工厂 `factory.build`，未命中再回落到
 * 本地专用实现。这样基础原语只需在 GeometryFactory 内联表登记一次，两侧同时生效；
 * 专用造型仍由 SceneBake 本地保留能力，不被简化版替换掉。
 */

import * as THREE from "three";
import { GeometryFactory } from "scene-framework-three";
import {
  ellipsoidGeometry,
  latheGeometry,
  roundedBoxGeometry,
  roundedCylinderGeometry,
  sweepGeometry,
} from "./geometry.js";
import type { SweepWidthAxis } from "./geometry.js";
import { applySurface } from "./surface.js";
import { skullCapGeometry } from "./cap.js";
import type { PlateOptions, RippleOptions } from "./surface.js";
import { extrudeGeometry } from "./extrude.js";
import { latheOptions, readNumber, readPlates, readRipple, sweepOptions } from "./kindParams.js";

/**
 * 扩展 kind 名：内容层 schema、几何工厂登记与配方引用共用同一组字符串。
 * 改名即破坏既有配方，必须与《通用框架构建方案》§4.3 的原语名单一起改。
 */
export const LATHE_KIND = "lathe";
export const SWEEP_KIND = "sweep";

/** 单例工厂：基础原语统一来源。 */
export const geometryFactory = new GeometryFactory();

// 挤出轮廓：实现留在 SceneBake 适配器，装配入口注入统一工厂，避免 three-kit 反向依赖。
geometryFactory.registerExtrude((params) => extrudeGeometry(params));
// lathe / sweep：同为烘焙专用造型（refine + ripple/plates/thickness 后处理），
// 通过注入位登记（05-C）；注册后 `GeometryFactory.has("lathe"|"sweep")` 命中，
// 内容层 builder 即可走统一工厂，未知/非法参数仍走显式报错路径。
geometryFactory.registerLathe((params) => bakeLatheFromParams(params));
geometryFactory.registerSweep((params) => bakeSweepFromParams(params));

/** 从烘焙参数抽取统一工厂可识别的字段（尺寸/圆角/分段）。 */
function toFactoryParams(options: {
  width: number;
  height: number;
  depth: number;
  radius?: number;
  segments?: number;
}): Record<string, unknown> {
  return {
    size: [options.width, options.height, options.depth],
    bevel: options.radius ?? 0,
    segments: options.segments,
  };
}

/** 圆角盒（烘焙专用：segments 细分 + bulge 外凸）。 */
export function bakeRoundedBox(options: {
  width: number;
  height: number;
  depth: number;
  radius: number;
  segments: number;
  bulge: number;
}): THREE.BufferGeometry {
  return roundedBoxGeometry(options);
}

/**
 * 盒：优先统一工厂；工厂未命中（或产品覆写缺失）回落到烘焙专用圆角盒。
 * 注意：工厂盒是 BoxGeometry 收缩简化版，不支持 bulge；需要外凸面时必须走本地实现。
 */
export function bakeBox(kind: string, options: {
  width: number;
  height: number;
  depth: number;
  radius: number;
  segments: number;
  bulge: number;
}): THREE.BufferGeometry {
  return (
    geometryFactory.build(kind, toFactoryParams(options)) ??
    roundedBoxGeometry(options)
  );
}

/** 端部圆角柱（烘焙专用：fillet 端部圆角）。 */
export function bakeRoundedCylinder(options: {
  radius: number;
  height: number;
  segments: number;
  fillet: number;
}): THREE.BufferGeometry {
  return roundedCylinderGeometry(options);
}

/** lathe 旋转剖面（烘焙专用：refine 细分 + ripple/plates/thickness 表面处理）。 */
export function bakeLathe(options: {
  profile: readonly (readonly [number, number])[];
  segments: number;
  refine: number;
  arcStartDeg?: number;
  arcLengthDeg?: number;
  arcStartEndDeg?: number;
  arcLengthEndDeg?: number;
  adaptive?: boolean;
  stationBudget?: number;
  ripple?: RippleOptions;
  thickness: number;
  plates?: PlateOptions;
}): THREE.BufferGeometry {
  const base = latheGeometry({
    profile: options.profile,
    segments: options.segments,
    refine: options.refine,
    arcStartDeg: options.arcStartDeg,
    arcLengthDeg: options.arcLengthDeg,
    arcStartEndDeg: options.arcStartEndDeg,
    arcLengthEndDeg: options.arcLengthEndDeg,
    adaptive: options.adaptive,
    stationBudget: options.stationBudget,
  });
  return applySurface(base, {
    ripple: options.ripple,
    thickness: options.thickness,
    plates: options.plates,
  });
}

/** sweep 脊线扫掠（烘焙专用：refine 细分 + 封口 + 表面处理）。 */
export function bakeSweep(options: {
  spine: readonly (readonly [number, number, number])[];
  radii: readonly (readonly [number, number])[];
  sides: number;
  refine: number;
  capStart: boolean;
  capEnd: boolean;
  ripple?: RippleOptions;
  thickness: number;
  plates?: PlateOptions;
  widthAxis?: SweepWidthAxis;
  clampToSpine?: boolean;
  adaptive?: boolean;
}): THREE.BufferGeometry {
  const base = sweepGeometry({
    spine: options.spine,
    radii: options.radii,
    sides: options.sides,
    refine: options.refine,
    capStart: options.capStart,
    capEnd: options.capEnd,
    widthAxis: options.widthAxis,
    clampToSpine: options.clampToSpine,
    adaptive: options.adaptive,
  });
  return applySurface(base, {
    ripple: options.ripple,
    thickness: options.thickness,
    plates: options.plates,
  });
}

/**
 * `lathe` 配方参数 → 几何（统一工厂登记用，也是内容 builder 的回落路径）。
 *
 * 参数表与 `content/props/lathe.ts` 的 schema 同源（`bake/kindParams.ts`），
 * 因此工厂与内容层不可能对同一份配方给出两种几何。
 */
export function bakeLatheFromParams(params: Readonly<Record<string, unknown>>): THREE.BufferGeometry {
  return bakeLathe({
    ...latheOptions(params),
    ripple: readRipple(params),
    thickness: readNumber(params, "thickness", 0, 0, 0.2),
    plates: readPlates(params),
  });
}

/** `sweep` 配方参数 → 几何（统一工厂登记用，也是内容 builder 的回落路径）。 */
export function bakeSweepFromParams(params: Readonly<Record<string, unknown>>): THREE.BufferGeometry {
  return bakeSweep({
    ...sweepOptions(params),
    ripple: readRipple(params),
    thickness: readNumber(params, "thickness", 0, 0, 0.2),
    plates: readPlates(params),
  });
}


/** 椭球（烘焙专用解析法线）。 */
export function bakeEllipsoid(options: {
  radii: readonly [number, number, number];
  segments: number;
  rings: number;
}): THREE.BufferGeometry {
  return ellipsoidGeometry(options);
}

/**
 * 发盖（烘焙专用）：贴着颅骨生成，边界只有底口，因此成壳只加一圈底唇边。
 *
 * ipple.cycles 在这里等于「一圈几道发绺」——skullCapGeometry 的 uv.x 是方位角，
 * 所以褶皱天然沿身体纵向走，不会像 lathe 那样绕圈。
 */
export function bakeSkullCap(options: {
  radii: readonly [number, number, number];
  front: number;
  back: number;
  segments: number;
  rings: number;
  volume?: number;
  sidePart?: number;
  ripple?: RippleOptions;
  thickness: number;
}): THREE.BufferGeometry {
  const base = skullCapGeometry({
    rx: options.radii[0],
    ry: options.radii[1],
    rz: options.radii[2],
    front: options.front,
    back: options.back,
    segments: options.segments,
    rings: options.rings,
    volume: options.volume,
    sidePart: options.sidePart,
  });
  return applySurface(base, { ripple: options.ripple, thickness: options.thickness });
}
/** 工厂是否已登记某基础 kind（供排障与诊断使用）。 */
export function hasAdapterKind(kind: string): boolean {
  return geometryFactory.has(kind);
}


/**
 * SceneBake 几何适配入口。
 *
 * 分层约定：
 * - 基础原语（盒/柱/球/圆环）的几何来源由 three-render-kit 的统一 GeometryFactory
 *   登记，离线烘焙与运行时装配共用同一份实现；产品层可通过 `registerInline` 追加。
 * - 本管线特有的造型（带 bulge 的 Minkowski 圆角盒、端部圆角柱、lathe、sweep）
 *   在 `shape/`；表面后处理（ripple 位移、成壳、分片甲）在 `post/`。
 *
 * 接入方式：props.ts 的各 kind 先尝试统一工厂 `factory.build`，未命中再回落到
 * 本地专用实现。这样基础原语只需在 GeometryFactory 内联表登记一次，两侧同时生效；
 * 专用造型仍由 SceneBake 本地保留能力，不被简化版替换掉。
 */

import * as THREE from "three";
import { GeometryFactory } from "scene-framework-three";
import { ellipsoidGeometry } from "./shape/ellipsoid.js";
import { latheGeometry } from "./shape/lathe.js";
import { roundedBoxGeometry, roundedCylinderGeometry } from "./shape/rounded.js";
import { sweepGeometry } from "./shape/sweep.js";
import type { RingSpacing, SectionOutline, SweepWidthAxis } from "./shape/types.js";



import { crestGeometry, skullCapGeometry } from "./shape/cap.js";
import type { CrestOptions } from "./shape/cap.js";
import { mergeGeometries } from "./topology/merge.js";
import { panelGeometry } from "./shape/panel.js";
import type { PanelHemOptions, PanelOptions, PanelOutline, PanelPleatsOptions, PanelSection } from "./shape/panel.js";
import { applyShapePost } from "./post/post.js";
import { openShellWindows, readOpenings } from "./shape/shellHoles.js";
import type { ShellWindowSpec } from "./shape/shellHoles.js";
import type { WarpOptions } from "./post/warp.js";
import { readRelief } from "./post/relief.js";
import type { ReliefBump } from "./post/relief.js";
import type { PlateOptions, RippleOptions } from "./post/surface.js";
import { extrudeGeometry } from "./shape/extrude.js";
import {
  latheOptions,
  readNumber,
  readPanel,
  readPlates,
  readPleats,
  readRipple,
  readWarp,
  sweepOptions,
} from "./params/readers/index.js";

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

/** 从烘焙参数抽取统一工厂可识别的字段（尺寸/圆角/分段/鼓腹）。 */
function toFactoryParams(options: {
  width: number;
  height: number;
  depth: number;
  radius?: number;
  segments?: number;
  bulge?: number;
}): Record<string, unknown> {
  return {
    size: [options.width, options.height, options.depth],
    bevel: options.radius ?? 0,
    segments: options.segments,
    // 鼓腹必须透传：工厂盒的顶层路由 box/crate/wall/floor 就是 roundedBoxGeometry，支持 bulge；
    // 漏这一项会让"行里有 bl、烘焙不出鼓包"，且三角数与 triOf（计 bulge 增面）对不上。
    bulge: options.bulge ?? 0,
  };
}

/**
 * 盒：优先统一工厂（其 box/crate/wall/floor 路由即 roundedBoxGeometry，支持 bulge）；
 * 工厂未命中时回落到烘焙专用圆角盒。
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

/** lathe 旋转剖面（烘焙专用：refine 细分 + ripple/pleats/plates/thickness 表面处理）。 */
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
  pleats?: PanelPleatsOptions;
  /** 环上取点：`arc` 弧长均分 / `chord` 弦长均分（均按含褶轮廓量）；缺省 / `angle` = 参数角。 */
  ringSpacing?: RingSpacing;
  /** 螺旋节距（米 / 整圈）；缺省 0 = 普通车削。 */
  pitch?: number;
  /** 母线弦高容限（米）：给出时不看 refine 倍数。 */
  refineSagitta?: number;
  warp?: WarpOptions;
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
    pleats: options.pleats,
    ringSpacing: options.ringSpacing,
    pitch: options.pitch,
    refineSagitta: options.refineSagitta,
  });
  // 变形顺序固定（`applyShapePost`）：褶在生成期已求值，本层只做 warp → surface。
  return applyShapePost(base, {
    warp: options.warp,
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
  warp?: WarpOptions;
  /** 截面轮廓（超椭圆 + 前后不对称）；缺省 = 椭圆，历史字节不变。 */
  section?: SectionOutline;
  /** 环上取点：`arc` 弧长均分；缺省 / `angle` = 参数角（历史字节不变）。 */
  ringSpacing?: RingSpacing;
  /** 侧壁法线来源：`section`（缺省，解析截面）/ `surface`（网格中心差分）。 */
  normalMode?: "section" | "surface";
  /** 脊线 / 半径重采样参数化：缺省 `uniform`（历史字节）。 */
  refineParam?: "uniform" | "chord" | "centripetal";
  /** 逐站倾斜表 `[[t, 度], …]`（归一化弧长）。 */
  tilt?: unknown;
  /** 脊线 / 半径重采样的曲高容限（米）：给出时不看 refine 倍数。 */
  refineSagitta?: number;
  /** 径向浮雕（鼻梁/眼窝/唇线）：成壳之前施加，位置在脊线参数空间里给出。 */
  relief?: readonly ReliefBump[];
  /** 开窗：在扫掠壳上挖洞并桥接内环（眼眶/口裂）。成壳之前施加。 */
  openings?: readonly ShellWindowSpec[];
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
    section: options.section,
    ringSpacing: options.ringSpacing,
    normalMode: options.normalMode,
    refineParam: options.refineParam,
    tilt: options.tilt,
    refineSagitta: options.refineSagitta,
  });
  // 顺序固定（定义在 `post.ts` 的 `applyShapePost` 里，四处共用一份）：
  // 基面 → 开窗 → relief（皮上起伏）→ warp（粗形）→ surface（厚度/板）；再把参数化查询接口透传。
  // relief 在 warp 之前：warp 改半径尺度，先浮雕再缩放会把起伏一起缩掉。
  // 开窗必须在 relief/surface 之前：它按栅格下标删 quad，成壳后就找不到那张栅格了。
  const shell =
    options.openings && options.openings.length > 0
      ? openShellWindows(base, options.sides, options.openings)
      : base;
  return applyShapePost(shell, {
    relief: options.relief,
    reliefSpine: options.spine,
    warp: options.warp,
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
    warp: readWarp(params),
    ripple: readRipple(params),
    thickness: readNumber(params, "thickness", 0, 0, 0.2),
    plates: readPlates(params),
  });
}

/** `sweep` 配方参数 → 几何（统一工厂登记用，也是内容 builder 的回落路径）。 */
export function bakeSweepFromParams(params: Readonly<Record<string, unknown>>): THREE.BufferGeometry {
  return bakeSweep({
    ...sweepOptions(params),
    warp: readWarp(params),
    relief: readRelief(params),
    openings: readOpenings(params),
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
  warp?: WarpOptions;
}): THREE.BufferGeometry {
  const base = ellipsoidGeometry({ radii: options.radii, segments: options.segments, rings: options.rings });
  // 椭球没有壳，thickness 传 0：`applySurface` 在该值下不生成壳，等价于只走 warp。
  return applyShapePost(base, { warp: options.warp, thickness: 0 });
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
  volumeTop?: number;
  volumeSide?: number;
  volumeBack?: number;
  sidePart?: number;
  sweepPart?: { deg: number; amp: number; sigmaDeg?: number };
  crest?: Omit<CrestOptions, "base"> & { base?: readonly [number, number, number] };
  warp?: WarpOptions;
  ripple?: RippleOptions;
  thickness: number;
}): THREE.BufferGeometry {
  const volume = options.volume ?? 0;
  // 颅顶高度与 skullCapGeometry 内部同一口径（`1 + volume + volumeTop`），
  // 顶束的根部要落在这条面上，否则根系会悬在发盖里或戳出去。
  const ay = options.radii[1] * Math.max(0.6, Math.min(1.6, 1 + volume + (options.volumeTop ?? 0)));

  const cap = skullCapGeometry({
    rx: options.radii[0],
    ry: options.radii[1],
    rz: options.radii[2],
    front: options.front,
    back: options.back,
    segments: options.segments,
    rings: options.rings,
    volume: options.volume,
    volumeTop: options.volumeTop,
    volumeSide: options.volumeSide,
    volumeBack: options.volumeBack,
    sidePart: options.sidePart,
    sweepPart: options.sweepPart,
  });

  const crest = options.crest;
  const base = crest
    ? mergeGeometries([
        cap,
        crestGeometry({ ...crest, base: crest.base ?? [0, ay * 0.96, -options.radii[2] * 0.16] }),
      ])
    : cap;
  return applyShapePost(base, {
    warp: options.warp,
    ripple: options.ripple,
    thickness: options.thickness,
  });
}
/**
 * 布板（烘焙专用）：随高度张开、可带褶与下摆外扩的布/皮。
 *
 * 与 `lathe` 的分工写在 `panel.ts` 头部：`lathe` 只做闭合回转体，凡是要
 * 「前襟随高度张开」的一律走 `panel`。成壳与布面起伏仍归表面层，
 * 所以 `wrinkle` 就是原来的 `ripple`（沿法线位移），与 `pleats`（改截面半径）分开。
 */
export function bakePanel(options: {
  spine: readonly (readonly [number, number, number])[];
  sections: readonly PanelSection[];
  sides: number;
  pleats?: PanelPleatsOptions;
  hem?: PanelHemOptions;
  outline?: PanelOutline;
  /** 弧上取点：`arc` 弧长均分；缺省 / `angle` = 参数角（纯圆弧布板字节不变）。没有 `chord`：见 `PanelOptions`。 */
  ringSpacing?: "angle" | "arc";
  warp?: WarpOptions;
  wrinkle?: RippleOptions;
  thickness: number;
}): THREE.BufferGeometry {
  const base = panelGeometry({
    spine: options.spine,
    sections: options.sections,
    sides: options.sides,
    pleats: options.pleats,
    hem: options.hem,
    outline: options.outline,
    ringSpacing: options.ringSpacing,
  } satisfies PanelOptions);
  return applyShapePost(base, {
    warp: options.warp,
    ripple: options.wrinkle,
    thickness: options.thickness,
  });
}

/** 工厂是否已登记某基础 kind（供排障与诊断使用）。 */
export function hasAdapterKind(kind: string): boolean {
  return geometryFactory.has(kind);
}


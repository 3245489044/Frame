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
import type { RingSpacing, SectionOutline, SweepWidthAxis } from "./geometry.js";
import { applySurface } from "./surface.js";
import { crestGeometry, skullCapGeometry } from "./cap.js";
import type { CrestOptions } from "./cap.js";
import { mergeGeometries } from "./merge.js";
import { panelGeometry } from "./panel.js";
import type { PanelHemOptions, PanelOptions, PanelOutline, PanelPleatsOptions, PanelSection } from "./panel.js";
import { applyWarp } from "./warp.js";
import type { WarpOptions } from "./warp.js";
import { applyRelief, buildReliefFrame, probeRelief, readRelief, reliefShiftAt } from "./relief.js";
import type { ReliefBump } from "./relief.js";
import type { PlateOptions, RippleOptions } from "./surface.js";
import { extrudeGeometry } from "./extrude.js";
import {
  latheOptions,
  readNumber,
  readPanel,
  readPlates,
  readPleats,
  readRipple,
  readWarp,
  sweepOptions,
} from "./kindParams.js";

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
  });
  // 变形顺序固定：褶现在在**生成期**求值（`revolveProfile` 的 `radiusAt`），
  // 这样「一圈按弧长取点」才能把褶算进轮廓；半径函数仍在成壳之前。
  const warped = options.warp ? applyWarp(base, options.warp) : base;
  return applySurface(warped, {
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
  /** 径向浮雕（鼻梁/眼窝/唇线）：成壳之前施加，位置在脊线参数空间里给出。 */
  relief?: readonly ReliefBump[];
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
  });
  // 顺序固定：脊线→几何 → warp（粗形）→ **relief（皮上起伏）** → surface（厚度/板）。
  // relief 必须在 warp 之后：warp 会改半径，先浮雕再缩放会把起伏一起缩掉。
  const relieved = options.relief && options.relief.length > 0
    ? applyRelief(base, options.spine, options.relief)
    : base;
  const warped = options.warp ? applyWarp(relieved, options.warp) : relieved;
  const out = applySurface(warped, {
    ripple: options.ripple,
    thickness: options.thickness,
    plates: options.plates,
  });
  // 把参数化曲面查询透传到**最终**几何：`applySurface` 会新建 geometry，userData 不继承，
  // 不透传的话这个接口在最外层就丢了，等于不存在。
  //
  // 语义边界（必须写清，否则调用方会拿它当「最终皮面」用）：
  // - `sample(t, φ)` 给出的是**放样基面**：放样本身那张面，不含 relief 起伏、不含壳厚；
  // - `shellOffset` 是壳厚（= thickness），要贴在壳外就沿法线再外移这个量；
  // - `reliefCount > 0` 说明这张基面上还叠着浮雕，浮雕是逐点变化的、无法用一个偏移表达，
  //   所以此处**不假装** sample 已经包含它。
  //
  // 这样定位类用途（「贴在第 0.55 站、90°、法线朝哪」）语义是精确的；要精确落在浮雕顶上
  // 的用途需要把浮雕求值也接进来，那是下一步，不是靠这里糊一层近似。
  const surface = base.userData["surface"] as Record<string, unknown> | undefined;
  if (surface !== undefined) {
    const bumps = options.relief ?? [];
    // 浮雕框架建一次：`reliefAt` 要把基面点投到**原始**脊线上取 (t, θ)。
    // 这一步不能省——sweep 的 t 是「细分后」脊线的弧长归一化，而 `applyRelief` 的 t 是
    // 「原始折线」的弧长归一化，两者分母不同。直接把调用方的 t 交给浮雕求值，位置会整体
    // 偏一段距离，症状是「浮雕没长在该长的地方」，而肉眼看不出是参数化问题。
    // 投影回原始脊线则自动完成这次映射，且与建造逐顶点走的路径完全一致。
    const frame = bumps.length > 0 ? buildReliefFrame(options.spine) : undefined;
    out.userData["surface"] = {
      ...surface,
      shellOffset: options.thickness,
      reliefCount: bumps.length,
      /**
       * 该 (t, φ) 处的浮雕位移量（米）。和 `shellOffset` 一样是**叠加量**而不是坐标：
       * 要落在浮雕面上就是 `sample(t,φ).point + normal·(shellOffset + reliefAt(t,φ))`。
       *
       * 拆成两个标量、而不让 `sample` 直接返回「含浮雕的面」，是因为浮雕是逐点变化的
       * 位移场：折进 sample 只能给近似值（且法线也随之改变），而近似在这里没有用——
       * 消费者要么只做定位（不需要浮雕），要么要精确落在浮雕顶上（需要精确位移）。
       */
      reliefAt: (t: number, phi: number): number => {
        if (frame === undefined) return 0;
        const baseSample = surface["sample"] as (
          t: number,
          phi: number,
        ) => { readonly point: readonly [number, number, number] };
        const probe = probeRelief(frame, baseSample(t, phi).point);
        if (probe === null) return 0;
        return reliefShiftAt(probe.t, probe.angle, bumps);
      },
    };
  }
  return out;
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
  return options.warp ? applyWarp(base, options.warp) : base;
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
  const warped = options.warp ? applyWarp(base, options.warp) : base;
  return applySurface(warped, { ripple: options.ripple, thickness: options.thickness });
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
  const warped = options.warp ? applyWarp(base, options.warp) : base;
  return applySurface(warped, { ripple: options.wrinkle, thickness: options.thickness });
}

/** 工厂是否已登记某基础 kind（供排障与诊断使用）。 */
export function hasAdapterKind(kind: string): boolean {
  return geometryFactory.has(kind);
}


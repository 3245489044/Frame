/**
 * C3 · 天空 / 环境 / 高度雾参数声明档（纯值层，零 THREE、零 GLSL、零 DOM）。
 *
 * 口径：
 * - 把天空构图（云量 / 天顶 / 地平线 / 暖带）、日晕强度、环境反射口径、高度雾参数
 *   收敛成可序列化档位；框架 `SkyDomeRig` / `FogRig` 与宿主后处理读取本档注入；
 * - 本层只持有字面量与纯函数合并 / 校验，不构造 Color、不挂 shader、不解析场景；
 * - 颜色以定长 rgb 三元组（0..1）声明，解包成 THREE.Color 由内核层负责。
 *
 * 与既有体系：
 * - 既有 `DEFAULT_SKY_PROFILE`（黄昏低地）与 `skyProfileSettings`（空岛白天）是运行时口径；
 *   本档把同一组构图参数上收为声明位，供关卡声明 / 门禁对拍 / 程序化选型；
 * - PMREM 失败降级 CubeTexture 已在框架 `environmentFallback` 落地，本档不重复兜底逻辑。
 */

import { clamp } from '../math/num.js';

/** 场景天空构图档：陆上黄昏低地 / 空岛白天高处 / 海上暴风压远景。 */
export type SkyMood = 'coast_dusk' | 'island_day' | 'storm_deck';

/** 天空构图档位声明。 */
export interface SkyProfileSpec {
  /** 构图档标识。 */
  readonly mood: SkyMood;
  /** 云层覆盖率阈值下沿（越低云越满）。 */
  readonly deckLo: number;
  /** 云层覆盖率阈值上沿。 */
  readonly deckHi: number;
  /** 地平线以下云海 / 暖色权重（0 = 暗海，1 = 照亮云海）。 */
  readonly lowerWarm: number;
  /** 天顶 rgb（0..1）。 */
  readonly zenith: readonly [number, number, number];
  /** 地平线朝阳侧 rgb（0..1，可 >1 表达 HDR 暖光）。 */
  readonly horizon: readonly [number, number, number];
  /** 地平线背离侧 rgb（0..1）。 */
  readonly horizonAway: readonly [number, number, number];
  /** 环境 IBL 强度（环境贴图从同一份天空烘出）。 */
  readonly envIntensity: number;
  /** 太阳直射强度；缺省由宿主默认档给。 */
  readonly sunIntensity?: number;
  /** 体积光通道是否启用；空岛通透空气可关。 */
  readonly volumetric?: boolean;
}

/** 高度雾 / 距离雾参数声明。 */
export interface FogSpec {
  /** 是否起雾；false 时密度归零（保留雾对象，避免反复增删场景雾）。 */
  readonly enabled: boolean;
  /** 雾色 rgb（0..1），对齐天空地平线。 */
  readonly color: readonly [number, number, number];
  /** 指数距离雾密度（FogExp2 density）；0 = 关雾。 */
  readonly density: number;
  /** 高度雾起点高度（米）：低于该高度雾更浓，高于则衰减；0 = 纯距离雾。 */
  readonly heightBase?: number;
  /** 高度雾随高度的衰减系数（米⁻¹）；0 = 不随高度分层。 */
  readonly heightFalloff?: number;
}

/** 日晕 / 太阳辉光分层口径（幂次 + 强度档，供天空 shader 取参）。 */
export interface SunGlareSpec {
  /** 近核日晕强度（pow(s,64) 一档）。 */
  readonly core: number;
  /** 外圈 mie 光晕强度（pow(s,8) 一档）。 */
  readonly halo: number;
  /** 盘面圆盘显式程度（pow(s,6000) 一档）。 */
  readonly disk: number;
}

/** 环境反射口径：PMREM 与降级 CubeTexture 两条路径统一反射强度。 */
export interface EnvironmentSpec {
  /** 环境反射强度（与 sky envIntensity 对齐，双路径同口径）。 */
  readonly envMapIntensity: number;
  /** PMREM 烘焙失败时是否允许降级纯色 CubeTexture（框架兜底已接线）。 */
  readonly allowFallback: boolean;
}

/** 三档天空构图。数值搬自既有运行时档位，未改观感；美术可在 spec 覆写。 */
export const SKY_PROFILES: Readonly<Record<SkyMood, SkyProfileSpec>> = {
  // 陆上 / 水图黄昏低地：云盖得满，远景靠云和雾收掉，地平线以下是暗海。
  coast_dusk: {
    mood: 'coast_dusk',
    deckLo: 0.31,
    deckHi: 0.5,
    lowerWarm: 0,
    zenith: [0.055, 0.085, 0.13],
    horizon: [0.95, 0.55, 0.28],
    horizonAway: [0.16, 0.22, 0.3],
    envIntensity: 2.0,
  },
  // 空岛白天高处：云退成碎云，脚下是被照亮的云海；冷亮透明的空气透视。
  island_day: {
    mood: 'island_day',
    deckLo: 0.6,
    deckHi: 0.8,
    lowerWarm: 0.92,
    zenith: [0.24, 0.44, 1.0],
    horizon: [1.15, 0.7, 0.5],
    horizonAway: [0.36, 0.45, 0.78],
    envIntensity: 1.1,
    sunIntensity: 4.2,
    volumetric: false,
  },
  // 海上 / 暴风压远景：云量更满、暖带更弱，远景被云层压暗。
  storm_deck: {
    mood: 'storm_deck',
    deckLo: 0.22,
    deckHi: 0.42,
    lowerWarm: 0.25,
    zenith: [0.07, 0.1, 0.14],
    horizon: [0.5, 0.42, 0.36],
    horizonAway: [0.18, 0.22, 0.26],
    envIntensity: 1.4,
  },
};

/** 各档雾默认口径。 */
export const FOG_PROFILES: Readonly<Record<SkyMood, FogSpec>> = {
  coast_dusk: {
    enabled: true,
    color: [0.188, 0.184, 0.165],
    density: 0.0036,
    heightFalloff: 0,
  },
  island_day: {
    enabled: true,
    color: [0.42, 0.49, 0.55],
    density: 0.0010,
    heightBase: 2,
    heightFalloff: 0.08,
  },
  storm_deck: {
    enabled: true,
    color: [0.18, 0.21, 0.23],
    density: 0.006,
    heightFalloff: 0.05,
  },
};

/** 日晕分层默认档（近核 / 外圈 / 盘面）。 */
export const SUN_GLARE: Readonly<Record<SkyMood, SunGlareSpec>> = {
  coast_dusk: { core: 2.2, halo: 0.14, disk: 110 },
  island_day: { core: 1.6, halo: 0.12, disk: 90 },
  storm_deck: { core: 0.9, halo: 0.08, disk: 40 },
};

/** 环境反射口径默认档。 */
export const ENVIRONMENT_DEFAULTS: EnvironmentSpec = {
  envMapIntensity: 0.18,
  allowFallback: true,
};

/** 取天空构图档；未知 mood 回退 coast_dusk。 */
export function skyProfile(mood: SkyMood): SkyProfileSpec {
  return SKY_PROFILES[mood] ?? SKY_PROFILES.coast_dusk;
}

/** 取雾档；未知 mood 回退 coast_dusk。 */
export function fogProfile(mood: SkyMood): FogSpec {
  return FOG_PROFILES[mood] ?? FOG_PROFILES.coast_dusk;
}

/** 取日晕档；未知 mood 回退 coast_dusk。 */
export function sunGlare(mood: SkyMood): SunGlareSpec {
  return SUN_GLARE[mood] ?? SUN_GLARE.coast_dusk;
}

const RANGE = {
  density: { min: 0, max: 0.2 },
  envIntensity: { min: 0, max: 4 },
  lowerWarm: { min: 0, max: 1 },
  channel: { min: 0, max: 1 },
  glare: { min: 0, max: 20 },
} as const;

function clampRgb(c: readonly number[]): readonly [number, number, number] {
  return [
    clamp(c[0] ?? 0, RANGE.channel.min, RANGE.channel.max),
    clamp(c[1] ?? 0, RANGE.channel.min, RANGE.channel.max),
    clamp(c[2] ?? 0, RANGE.channel.min, RANGE.channel.max),
  ];
}

/**
 * 合并天空档与局部覆写：档值打底，覆写逐项覆盖；数值夹取到合法区间。
 * 纯函数：不修改入参，返回新档位；不构造 THREE。
 */
export function applySkyProfile(
  mood: SkyMood,
  override: Partial<SkyProfileSpec> = {},
): SkyProfileSpec {
  const base = skyProfile(mood);
  return {
    mood,
    deckLo: clamp(override.deckLo ?? base.deckLo, 0, 1),
    deckHi: clamp(override.deckHi ?? base.deckHi, 0, 1),
    lowerWarm: clamp(override.lowerWarm ?? base.lowerWarm, RANGE.lowerWarm.min, RANGE.lowerWarm.max),
    zenith: override.zenith ? clampRgb(override.zenith) : base.zenith,
    horizon: override.horizon ? clampRgb(override.horizon) : base.horizon,
    horizonAway: override.horizonAway ? clampRgb(override.horizonAway) : base.horizonAway,
    envIntensity: clamp(
      override.envIntensity ?? base.envIntensity,
      RANGE.envIntensity.min,
      RANGE.envIntensity.max,
    ),
    sunIntensity: override.sunIntensity ?? base.sunIntensity,
    volumetric: override.volumetric ?? base.volumetric,
  };
}

/**
 * 合并雾档与局部覆写：档值打底，密度 / 雾色夹取；高度雾参数可选。
 * 纯函数：不修改入参，返回新档位。
 */
export function applyFogProfile(
  mood: SkyMood,
  override: Partial<FogSpec> = {},
): FogSpec {
  const base = fogProfile(mood);
  return {
    enabled: override.enabled ?? base.enabled,
    color: override.color ? clampRgb(override.color) : base.color,
    density: clamp(override.density ?? base.density, RANGE.density.min, RANGE.density.max),
    heightBase: override.heightBase ?? base.heightBase,
    heightFalloff: override.heightFalloff ?? base.heightFalloff,
  };
}

/** 校验天空 / 雾档位结构；返回问题描述数组，空数组 = 通过。 */
export function validateSkyProfile(spec: SkyProfileSpec): readonly string[] {
  const issues: string[] = [];
  if (!(spec.deckLo <= spec.deckHi)) issues.push('deckLo 必须 ≤ deckHi');
  if (spec.lowerWarm < 0 || spec.lowerWarm > 1) issues.push('lowerWarm 须在 0..1');
  for (const [label, c] of [
    ['zenith', spec.zenith],
    ['horizon', spec.horizon],
    ['horizonAway', spec.horizonAway],
  ] as const) {
    if (c.length !== 3) issues.push(`${label} 必须是定长 rgb 三元组`);
  }
  if (spec.envIntensity < 0) issues.push('envIntensity 不得为负');
  return issues;
}

/** 校验雾档结构；空数组 = 通过。 */
export function validateFogSpec(spec: FogSpec): readonly string[] {
  const issues: string[] = [];
  if (spec.density < 0) issues.push('fog density 不得为负');
  if (spec.color.length !== 3) issues.push('雾色必须是定长 rgb 三元组');
  return issues;
}

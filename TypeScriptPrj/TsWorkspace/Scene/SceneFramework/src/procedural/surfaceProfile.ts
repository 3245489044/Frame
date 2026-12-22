/**
 * 表面烘焙档位表：每份预设"该怎么用"的唯一出处。
 *
 * 为什么要有这张表：`normalStrength` 曾经是各使用方随手填的数字（地面类填到 16–26、
 * 集装箱填 8），没有单位也没有基准，结果同一块沥青在不同分辨率下凹凸差一倍，
 * 近景还会糊成"揉皱的锡纸"/"电视雪花"。把"强度、平铺物理尺寸、像素边长、各向异性"
 * 收进框架，使用方只查表，就不再有第二处口径。
 *
 * - `normalStrength`：UV 空间坡度（`bakeMapPixels` 内部按 256px 归一，跨分辨率等效）；
 * - `tileMeters`：一张图块对应多少米 —— 贴图按**物理尺寸**平铺，不再按物体自身 UV，
 *   于是 6m 集装箱与 12m 集装箱的波纹节距一致，不会一个大一个小；
 * - `size`：烘焙边长。256 是"近景够看 + 启动时间可接受"的折中（512 的成本是 4 倍）；
 * - `anisotropy`：侧看长墙时的各向异性档位（默认 8 在掠射角下会把波纹糊成一片）。
 */

/** 单份预设的烘焙档位。 */
export interface SurfaceProfile {
  readonly normalStrength: number;
  /**
   * 一张贴图覆盖的物理尺寸（米）：
   * - 标量 = 各向同性（旧材质，`repeat`/旧 UV 路径口径）；
   * - `[along, across]` = 方向性表面（木纹等）：沿纹与横纹各一张 tile 的边长。
   */
  readonly tileMeters: number | readonly [number, number];
  readonly size: number;
  readonly anisotropy: number;
}

/** 取 `[along, across]` 二元组：标量档位按各向同性展开。 */
export function tileMetersOf(profile: Pick<SurfaceProfile, "tileMeters">): readonly [number, number] {
  const t = profile.tileMeters;
  return typeof t === "number" ? [t, t] : [t[0], t[1]];
}

export const SURFACE_PROFILES: Readonly<Record<string, SurfaceProfile>> = {
  // 侧板波纹：节距 0.24m × 10 肋 = 2.44m 一块，与集装箱实际板宽对齐。
  corrugated: { normalStrength: 6, tileMeters: 2.44, size: 256, anisotropy: 16 },
  asphalt: { normalStrength: 4, tileMeters: 3, size: 256, anisotropy: 16 },
  concrete_slab: { normalStrength: 3, tileMeters: 2.5, size: 512, anisotropy: 16 },
  concrete: { normalStrength: 3, tileMeters: 2, size: 512, anisotropy: 16 },
  gravel: { normalStrength: 4, tileMeters: 2, size: 512, anisotropy: 16 },
  dirt: { normalStrength: 3, tileMeters: 3, size: 512, anisotropy: 16 },
  galvanized: { normalStrength: 4, tileMeters: 2, size: 512, anisotropy: 16 },
  painted_steel: { normalStrength: 4, tileMeters: 2, size: 512, anisotropy: 16 },
  gunmetal: { normalStrength: 3, tileMeters: 1, size: 512, anisotropy: 16 },
  // 木料为方向性表面：tileMeters = [沿纹, 横纹]；512px 下沿纹 427 px/m、横纹 1707 px/m。
  wood_boards: { normalStrength: 2.4, tileMeters: [1.2, 0.4], size: 512, anisotropy: 16 },
  wood: { normalStrength: 2.4, tileMeters: [1.2, 0.3], size: 512, anisotropy: 16 },
  weathered_wood: { normalStrength: 2.4, tileMeters: [1.2, 0.3], size: 512, anisotropy: 16 },
  rust: { normalStrength: 4, tileMeters: 1.5, size: 256, anisotropy: 8 },
  brushed_metal: { normalStrength: 2, tileMeters: 1, size: 256, anisotropy: 16 },
  scratch_paint: { normalStrength: 2, tileMeters: 1, size: 256, anisotropy: 8 },
  rubber: { normalStrength: 3, tileMeters: 1, size: 256, anisotropy: 8 },
  fabric: { normalStrength: 1, tileMeters: 0.5, size: 256, anisotropy: 8 },
  // 石垣砌石：2m 一块覆盖 4~5 皮乱石/错缝石，512 起步保住 2~3cm 灰缝。
  stone_masonry: { normalStrength: 4.5, tileMeters: 2, size: 512, anisotropy: 16 },
  // 切石/细凿面：单块面在同一张 1.5m 图内，凿痕与崩边更浅。
  stone_dressed: { normalStrength: 3, tileMeters: 1.5, size: 512, anisotropy: 16 },
  // 天然岩体：层理与节理尺度大，3m 一块，掠射角不靠高各向异性。
  natural_rock: { normalStrength: 5, tileMeters: 3, size: 512, anisotropy: 8 },
  // 砾石床：1.5m 一块压住 14~20 颗角砾，边缘按各向异性保细节。
  gravel_bed: { normalStrength: 4, tileMeters: 1.5, size: 512, anisotropy: 16 },
  // 光学表面（玻璃）：无凹凸（normalStrength 0）；不烘 PBR 三件套，仅登记档位元数据。
  glass_smooth: { normalStrength: 0, tileMeters: 2, size: 256, anisotropy: 8 },
};

/** 未知预设的兜底档位：宁可平一点，也不要糊成噪点。 */
export const DEFAULT_SURFACE_PROFILE: SurfaceProfile = {
  normalStrength: 3,
  tileMeters: 2,
  size: 256,
  anisotropy: 8,
};

/**
 * 按画质档的贴图边长倍率（乘在 profile 基准 `size` 上）。
 *
 * 低档/test 保持 256 不动；high/ultra 提到 512，只提高清档烘焙分辨率，不新增贴图通道。
 * 512 相对 256 的显存/烘焙成本是 4 倍，所以倍率只在高档放开，中档仍压在基准。
 * 倍率归这张表一份，产品侧不写 256/512 这种第二组常数。
 */
export const SURFACE_SIZE_SCALE: Readonly<Record<string, number>> = {
  test: 1,
  low: 1,
  medium: 1.5,
  high: 2,
  ultra: 2,
  /** 主角/近景档：在基准 512 上 ×2 → 1024（`surfaceSizeFor` 上限 1024）。 */
  hero: 2,
};

/** 取某画质档下、某预设的烘焙边长（夹在 16 与 1024 之间，对齐 2 的幂）。 */
export function surfaceSizeFor(profile: SurfaceProfile, quality?: string): number {
  const scale = SURFACE_SIZE_SCALE[quality ?? "medium"] ?? 1;
  const raw = profile.size * scale;
  const pow = Math.pow(2, Math.round(Math.log2(Math.max(16, Math.min(1024, raw)))));
  return Math.round(pow);
}

export function surfaceProfileOf(preset: string): SurfaceProfile {
  return SURFACE_PROFILES[preset] ?? DEFAULT_SURFACE_PROFILE;
}

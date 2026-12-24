/**
 * 预算：单源默认值 + 配方覆盖 + 命令行覆盖（后者仅限调试）。
 * 门禁读的是合并后的结果，绝不各自内置一份默认值。
 *
 * 切片 04 新增的三组开关都守同一条纪律：**缺省值 = 历史行为**——
 * `preview.renderer="raster"`、`atlas.enabled=false`、`lod.tiers=high/medium/low`（只登记不产二进制）。
 * 于是不带这些字段的既有配方，产物与改动前逐位一致。
 */

import { LodError, planLodTiers, type LodTier } from "scene-framework";
import { SceneBakeError } from "../errors.js";
import type { AtlasBudget, LodBudget, LodTierSimplifyBudget, PreviewBudget, PreviewRenderer } from "./schema.js";

export const DEFAULT_PREVIEW_BUDGET: Readonly<Required<PreviewBudget>> = {
  size: 192,
  views: ["iso", "front", "top"],
  gutter: 8,
  minCoverage: 0.12,
  maxCoverage: 0.9,
  minSilhouetteIou: 0.85,
  maxCoverageDelta: 0.08,
  maxHashDistance: 6,
  shading: "solid",
  ao: true,
  renderer: "raster",
  samples: 4,
  shadows: true,
  environmentIntensity: 0.6,
};

/** 单档解析形态：预算是 null 表示该档不做预算对账。 */
export interface ResolvedLodTier {
  readonly name: string;
  readonly density: number;
  readonly maxTriangles: number | null;
  /** 约束简化（仅在配方声明了 `simplify` 时出现；缺省键不写，保证存量档位形态逐位不变）。 */
  readonly simplify?: ResolvedLodSimplify;
}

/** 约束简化的解析形态（目标口径 + 保留项，缺省值全部落定）。 */
export interface ResolvedLodSimplify {
  readonly target: { readonly mode: "ratio" | "triangles" | "vertices"; readonly value: number } | null;
  readonly preserve: {
    readonly materialBoundaries: boolean;
    readonly boundary: boolean;
    readonly featureEdges: boolean;
  };
}

const SIMPLIFY_TARGET_MODES = new Set(["ratio", "triangles", "vertices"]);

/**
 * 单档唯一三角目标：声明了 `simplify.target` 就按显式口径算，否则按 density × 源唯一三角数（历史口径）。
 * 顶点口径按闭合流形 F ≈ 2V 反推（`vertices = V` → 目标三角数 = 2 × (V − 2)）。
 */
export function lodTierTargetTriangles(
  tier: Pick<ResolvedLodTier, "density" | "simplify">,
  sourceTriangles: number,
): number {
  const target = tier.simplify?.target;
  if (!target) return Math.round(sourceTriangles * tier.density);
  switch (target.mode) {
    case "ratio":
      return Math.round(sourceTriangles * target.value);
    case "triangles":
      return Math.round(target.value);
    case "vertices":
      return Math.round(2 * Math.max(0, target.value - 2));
  }
}

export interface ResolvedLodBudget {
  readonly tiers: readonly ResolvedLodTier[];
}

export interface ResolvedAtlasBudget {
  readonly enabled: boolean;
  readonly slack: number;
  readonly allowRotate: boolean;
}

/**
 * 米制 UV：把参数域 UV 重标成「一个平铺周期的真实长度」。
 *
 * 缺省 0.5 m 一平铺：512px 贴图 ≈ 1024 texel/m，角色近景够用、远景也不过采样。
 * 关掉（`metersPerTile: null`）即保持历史行为（参数域 UV、跨件密度不一致）。
 */
export interface ResolvedUvBudget {
  readonly metersPerTile: number | null;
  /** 接缝相位：`world` = 每件 u=0 对齐世界 +X 方位（默认）；`parametric` = 历史行为。 */
  readonly seamPhase: "world" | "parametric";
}

/**
 * 表面层：与 kind 无关的几何增强，对**所有**道具生效。
 *
 * 三个开关都关时产物与历史件逐位一致（这是必须守住的既有纪律）。
 * 打开 `fuse` 会把「一对象多批实例」摊平成一个对象一份世界空间几何：
 * 只有摊平之后接触 AO 才有意义（实例共享几何时 AO 只能烘一次，等于没烘）。
 */
export interface ResolvedSurface {
  /** 摊平成一对象一几何（多材质 → 多网格）。 */
  readonly fuse: boolean;
  /** 折痕法线阈值（度）；null = 保留几何自带法线。 */
  readonly crease: number | null;
  /** 接触 AO；null = 不烘。 */
  readonly ao: { readonly voxel: number | null; readonly distance: number | null; readonly strength: number } | null;
  /** 焊接容差（米）；null = 不焊接。 */
  readonly weld: number | null;
}

export const DEFAULT_SURFACE: Readonly<ResolvedSurface> = {
  fuse: false,
  crease: null,
  ao: null,
  weld: null,
};


export interface ResolvedBudget {
  readonly maxTriangles: number;
  readonly maxMeshes: number;
  readonly maxTextureSize: number;
  readonly maxFileBytes: number;
  readonly textures: "none" | "embedded";
  readonly preview: Required<PreviewBudget>;
  readonly lod: ResolvedLodBudget;
  readonly atlas: ResolvedAtlasBudget;
  readonly uv: ResolvedUvBudget;
}

/** 缺省三档：高精度复用单件预算上限，因此「源模型就超预算」能被显式判出来。 */
const DEFAULT_LOD_TIERS: readonly ResolvedLodTier[] = [
  { name: "high", density: 1, maxTriangles: null },
  { name: "medium", density: 0.5, maxTriangles: null },
  { name: "low", density: 0.25, maxTriangles: null },
];

export const DEFAULT_BUDGET: Readonly<ResolvedBudget> = {
  maxTriangles: 20000,
  maxMeshes: 400,
  maxTextureSize: 256,
  maxFileBytes: 8 * 1024 * 1024,
  /** 默认程序化：不内嵌贴图，体积只由几何与 JSON 决定。 */
  textures: "none",
  preview: DEFAULT_PREVIEW_BUDGET,
  lod: { tiers: DEFAULT_LOD_TIERS },
  atlas: { enabled: false, slack: 1.2, allowRotate: true },
  uv: { metersPerTile: 0.5, seamPhase: "world" },
};

/** 合并过程中的可变形态（对外仍返回只读的 ResolvedBudget）。 */
type MutableBudget = {
  maxTriangles: number;
  maxMeshes: number;
  maxTextureSize: number;
  maxFileBytes: number;
  textures: "none" | "embedded";
  preview: Required<PreviewBudget>;
  lod: { tiers: ResolvedLodTier[] };
  atlas: ResolvedAtlasBudget;
  uv: { metersPerTile: number | null; seamPhase: "world" | "parametric" };
};

const ALLOWED_VIEWS = new Set(["iso", "front", "top", "back", "bottom"]);
const ALLOWED_RENDERERS = new Set<PreviewRenderer>(["raster", "offscreen", "auto"]);

function assertNumber(name: string, value: unknown, min: number, max: number): number {
  if (typeof value !== "number" || !Number.isFinite(value) || value < min || value > max) {
    throw new SceneBakeError(
      "recipe/budget-invalid",
      `预算项 ${name} 必须是 ${min}..${max} 的有限数字，实际: ${String(value)}`,
      { name, value },
    );
  }
  return value;
}

function assertBoolean(name: string, value: unknown): boolean {
  if (typeof value !== "boolean") {
    throw new SceneBakeError("recipe/budget-invalid", `预算项 ${name} 必须是布尔，实际: ${String(value)}`, { name, value });
  }
  return value;
}

/** 贴图边长只允许 2 的幂档位，避免隐式降档。 */
export function normalizeTextureSize(size: number): number {
  const allowed = [64, 128, 256, 512, 1024];
  let best = allowed[0];
  for (const candidate of allowed) if (candidate <= size) best = candidate;
  return best;
}

function resolveLodSimplify(tierName: string, simplify: LodTierSimplifyBudget): ResolvedLodSimplify {
  const invalid = (message: string, detail: Record<string, unknown> = {}): SceneBakeError =>
    new SceneBakeError("recipe/budget-invalid", `budget.lod.tiers[${tierName}].simplify: ${message}`, {
      tier: tierName,
      ...detail,
    });
  let target: ResolvedLodSimplify["target"] = null;
  if (simplify.target !== undefined) {
    const t = simplify.target;
    if (!SIMPLIFY_TARGET_MODES.has(t.mode)) {
      throw invalid(`target.mode 只接受 ratio / triangles / vertices，实际: ${String(t.mode)}`, { value: t.mode });
    }
    if (typeof t.value !== "number" || !Number.isFinite(t.value) || t.value <= 0) {
      throw invalid(`target.value 必须是正有限数，实际: ${String(t.value)}`, { value: t.value });
    }
    if (t.mode === "ratio" && t.value > 1) {
      throw invalid(`target.mode="ratio" 的 value 必须落在 (0, 1]，实际: ${String(t.value)}`, { value: t.value });
    }
    target = { mode: t.mode, value: t.value };
  }
  const p = simplify.preserve ?? {};
  for (const [key, value] of Object.entries(p)) {
    if (value !== undefined && typeof value !== "boolean") {
      throw invalid(`preserve.${key} 必须是布尔，实际: ${String(value)}`, { key });
    }
  }
  return {
    target,
    preserve: {
      materialBoundaries: p.materialBoundaries ?? true,
      boundary: p.boundary ?? true,
      featureEdges: p.featureEdges ?? true,
    },
  };
}

/** 解析档位表：高精度档缺预算时沿用单件上限，其余档不设上限。 */
function resolveLodTiers(
  layer: LodBudget | ResolvedLodBudget,
  fallbackMaxTriangles: number,
): ResolvedLodTier[] {
  if (layer.tiers === undefined) return [...DEFAULT_LOD_TIERS];
  if (!Array.isArray(layer.tiers) || layer.tiers.length === 0) {
    throw new SceneBakeError("recipe/budget-invalid", "budget.lod.tiers 必须是非空数组", { tiers: layer.tiers });
  }
  return layer.tiers.map((tier) => ({
    name: tier.name,
    density: tier.density,
    maxTriangles: tier.maxTriangles ?? (tier.density >= 1 ? fallbackMaxTriangles : null),
    ...(tier.simplify !== undefined ? { simplify: resolveLodSimplify(tier.name, tier.simplify) } : {}),
  }));
}

function resolveAtlasBudget(layer: AtlasBudget): ResolvedAtlasBudget {
  const enabled = layer.enabled === undefined ? DEFAULT_BUDGET.atlas.enabled : assertBoolean("atlas.enabled", layer.enabled);
  const slack = layer.slack === undefined ? DEFAULT_BUDGET.atlas.slack : assertNumber("atlas.slack", layer.slack, 1, 8);
  const allowRotate =
    layer.allowRotate === undefined
      ? DEFAULT_BUDGET.atlas.allowRotate
      : assertBoolean("atlas.allowRotate", layer.allowRotate);
  return { enabled, slack, allowRotate };
}

/**
 * 可参与合并的层：既接受配方侧的原声明，也接受已解析预算（`DEFAULT_BUDGET` 就是后者）。
 * 后者用于「默认值再被覆盖一次」的场景，合并必须幂等。
 */
type BudgetLayer = {
  readonly maxTriangles?: number;
  readonly maxMeshes?: number;
  readonly maxTextureSize?: number;
  readonly maxFileBytes?: number;
  readonly textures?: "none" | "embedded";
  readonly preview?: PreviewBudget;
  readonly lod?: LodBudget | ResolvedLodBudget;
  readonly atlas?: AtlasBudget | ResolvedAtlasBudget;
  readonly uv?: { readonly metersPerTile?: number | null; readonly seamPhase?: "world" | "parametric" };
};

export function mergeBudget(base: BudgetLayer | undefined, override: BudgetLayer | undefined): ResolvedBudget {
  const layers = [base, override].filter((item): item is BudgetLayer => item !== undefined);
  const result: MutableBudget = {
    maxTriangles: DEFAULT_BUDGET.maxTriangles,
    maxMeshes: DEFAULT_BUDGET.maxMeshes,
    maxTextureSize: DEFAULT_BUDGET.maxTextureSize,
    maxFileBytes: DEFAULT_BUDGET.maxFileBytes,
    textures: DEFAULT_BUDGET.textures,
    preview: { ...DEFAULT_PREVIEW_BUDGET },
    lod: { tiers: [...DEFAULT_LOD_TIERS] },
    atlas: { ...DEFAULT_BUDGET.atlas },
    uv: { ...DEFAULT_BUDGET.uv },
  };

  for (const layer of layers) {
    if (layer.maxTriangles !== undefined) result.maxTriangles = assertNumber("maxTriangles", layer.maxTriangles, 1, 5_000_000);
    if (layer.maxMeshes !== undefined) result.maxMeshes = assertNumber("maxMeshes", layer.maxMeshes, 1, 100_000);
    if (layer.maxTextureSize !== undefined) {
      const size = assertNumber("maxTextureSize", layer.maxTextureSize, 64, 2048);
      result.maxTextureSize = normalizeTextureSize(size);
    }
    if (layer.maxFileBytes !== undefined) {
      result.maxFileBytes = assertNumber("maxFileBytes", layer.maxFileBytes, 1024, 512 * 1024 * 1024);
    }
    if (layer.textures !== undefined) {
      if (layer.textures !== "none" && layer.textures !== "embedded") {
        throw new SceneBakeError(
          "recipe/budget-invalid",
          `budget.textures 只接受 none / embedded，实际: ${String(layer.textures)}`,
          { textures: layer.textures },
        );
      }
      result.textures = layer.textures;
    }
    if (layer.uv) {
      const meters = layer.uv.metersPerTile;
      if (meters === null) {
        result.uv.metersPerTile = null;
      } else if (meters !== undefined) {
        result.uv.metersPerTile = assertNumber("uv.metersPerTile", meters, 0.01, 50);
      }
      const phase = layer.uv.seamPhase;
      if (phase !== undefined) {
        if (phase !== "world" && phase !== "parametric") {
          throw new SceneBakeError(
            "recipe/budget-invalid",
            `uv.seamPhase 只接受 world / parametric，实际: ${String(phase)}`,
            { value: phase },
          );
        }
        result.uv.seamPhase = phase;
      }
    }
    if (layer.preview) {
      const preview = layer.preview;
      if (preview.size !== undefined) result.preview.size = assertNumber("preview.size", preview.size, 64, 1024);
      if (preview.gutter !== undefined) result.preview.gutter = assertNumber("preview.gutter", preview.gutter, 0, 64);
      if (preview.minCoverage !== undefined) result.preview.minCoverage = assertNumber("preview.minCoverage", preview.minCoverage, 0, 1);
      if (preview.maxCoverage !== undefined) result.preview.maxCoverage = assertNumber("preview.maxCoverage", preview.maxCoverage, 0, 1);
      if (preview.minSilhouetteIou !== undefined) result.preview.minSilhouetteIou = assertNumber("preview.minSilhouetteIou", preview.minSilhouetteIou, 0, 1);
      if (preview.maxCoverageDelta !== undefined) result.preview.maxCoverageDelta = assertNumber("preview.maxCoverageDelta", preview.maxCoverageDelta, 0, 1);
      if (preview.maxHashDistance !== undefined) result.preview.maxHashDistance = assertNumber("preview.maxHashDistance", preview.maxHashDistance, 0, 64);
      if (preview.shading !== undefined) {
        if (preview.shading !== "solid" && preview.shading !== "wire" && preview.shading !== "both") {
          throw new SceneBakeError(
            "recipe/budget-invalid",
            `preview.shading 只接受 solid / wire / both，实际: ${String(preview.shading)}`,
            { shading: preview.shading },
          );
        }
        result.preview.shading = preview.shading;
      }
      if (preview.ao !== undefined) result.preview.ao = assertBoolean("preview.ao", preview.ao);
      if (preview.renderer !== undefined) {
        if (!ALLOWED_RENDERERS.has(preview.renderer)) {
          throw new SceneBakeError(
            "recipe/budget-invalid",
            `preview.renderer 只接受 raster / offscreen / auto，实际: ${String(preview.renderer)}`,
            { renderer: preview.renderer },
          );
        }
        result.preview.renderer = preview.renderer;
      }
      if (preview.samples !== undefined) result.preview.samples = assertNumber("preview.samples", preview.samples, 0, 16);
      if (preview.shadows !== undefined) result.preview.shadows = assertBoolean("preview.shadows", preview.shadows);
      if (preview.environmentIntensity !== undefined) {
        result.preview.environmentIntensity = assertNumber("preview.environmentIntensity", preview.environmentIntensity, 0, 8);
      }
      if (preview.views !== undefined) {
        if (preview.views.length === 0) {
          throw new SceneBakeError("recipe/budget-invalid", "preview.views 不能为空", { views: preview.views });
        }
        for (const view of preview.views) {
          if (!ALLOWED_VIEWS.has(view)) {
            throw new SceneBakeError("recipe/budget-invalid", `未知预览视图: ${String(view)}`, { view });
          }
        }
        result.preview.views = [...preview.views];
      }
    }
    if (layer.lod !== undefined) {
      result.lod.tiers = resolveLodTiers(layer.lod, result.maxTriangles);
      // 档位合法性（空名 / 重复名 / 密度越界）不在这里另立一套：借 FW 同一套规则判。
      try {
        planLodTiers(0, result.lod.tiers.map(toFwTier));
      } catch (error) {
        if (error instanceof LodError) {
          throw new SceneBakeError("recipe/budget-invalid", `budget.lod.tiers 非法: ${error.message}`, {
            code: error.code,
            detail: error.detail,
          });
        }
        throw error;
      }
    }
    if (layer.atlas !== undefined) {
      result.atlas = resolveAtlasBudget(layer.atlas);
    }
  }

  if (result.preview.minCoverage > result.preview.maxCoverage) {
    throw new SceneBakeError(
      "recipe/budget-invalid",
      `minCoverage(${result.preview.minCoverage}) 不能大于 maxCoverage(${result.preview.maxCoverage})`,
    );
  }

  // 缺省高精度档对齐单件预算上限：这样「源模型本身就超预算」在任何配方上都能被登记出来，
  // 而不是只有显式写了 lod.tiers 的配方才看得到超档。
  result.lod.tiers = result.lod.tiers.map((tier) =>
    tier.maxTriangles === null && tier.density >= 1 ? { ...tier, maxTriangles: result.maxTriangles } : tier,
  );

  return result;
}

/** 解析档位 → FW 档位（null 预算在 FW 侧等价于「不对账」）。 */
function toFwTier(tier: ResolvedLodTier): LodTier {
  return tier.maxTriangles === null
    ? { name: tier.name, density: tier.density }
    : { name: tier.name, density: tier.density, maxTriangles: tier.maxTriangles };
}

/** 表面层的原声明形态（配方 `surface` 段 / 命令行覆盖共用）。 */
export interface SurfaceLayerDecl {
  readonly fuse?: boolean;
  readonly crease?: number;
  readonly ao?: false | { voxel?: number; distance?: number; strength?: number };
  readonly weld?: number;
}

/**
 * 表面层合并：配方 `surface` + 命令行覆盖。
 *
 * 缺省全关（历史件逐位复现）；命令行覆盖只用于批量试跑，与 budgetOverride 同一性质。
 */
export function resolveSurface(
  decl: SurfaceLayerDecl | undefined,
  override?: SurfaceLayerDecl,
): ResolvedSurface {
  const layers = [decl, override].filter((item): item is SurfaceLayerDecl => item !== undefined && item !== null);
  const result: {
    fuse: boolean;
    crease: number | null;
    ao: { voxel: number | null; distance: number | null; strength: number } | null;
    weld: number | null;
  } = { fuse: false, crease: null, ao: null, weld: null };

  for (const layer of layers) {
    if (layer.fuse !== undefined) result.fuse = assertBoolean("surface.fuse", layer.fuse);
    if (layer.crease !== undefined) {
      result.crease = layer.crease === null ? null : assertNumber("surface.crease", layer.crease, 0, 180);
    }
    if (layer.weld !== undefined) {
      result.weld = layer.weld === null ? null : assertNumber("surface.weld", layer.weld, 1e-7, 1);
    }
    if (layer.ao !== undefined) {
      if (layer.ao === false) {
        result.ao = null;
      } else {
        const strength = layer.ao.strength === undefined ? 0.45 : assertNumber("surface.ao.strength", layer.ao.strength, 0, 1);
        result.ao = {
          voxel: layer.ao.voxel === undefined ? null : assertNumber("surface.ao.voxel", layer.ao.voxel, 1e-4, 1),
          distance: layer.ao.distance === undefined ? null : assertNumber("surface.ao.distance", layer.ao.distance, 1e-3, 5),
          strength,
        };
      }
    }
  }

  return result;
}

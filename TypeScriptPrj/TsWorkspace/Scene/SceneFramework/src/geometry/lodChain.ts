/**
 * LOD 链（LodChain/v1）—— 构建期预烘与运行时按需生成共用的**同一个**生成器。
 *
 * 为什么放在 scene-framework：SceneBake（Node 构建期）与产品运行时（浏览器 Worker）
 * 必须产同 schema、同版本、同键的 LOD 链，否则「构建期预烘的层级」与「运行时生成的层级」
 * 是两套互不认账的产物（Unreal 的 DDC 键冲突教训）。这里不碰 THREE / DOM / Node API：
 * 输入裸几何数组，输出可直接建 BufferGeometry 的裸数组，Worker 里也能跑。
 *
 * 档位语义（与 AssetLibrary 的 high/medium/low 对齐）：
 * - level 0 = 源几何（density 1，switchDistance 0）；
 * - level ≥ 1 = 用 `simplifyMesh`（QEM 塌边，确定性）按 density 折减到目标三角数；
 * - `switchDistance` 是「相机距离 ≥ 该值时切到本层」的米制阈值，由裁撤器 / LOD 调度消费。
 *
 * 折不动的档（目标为 0 / 全被合法性检查拒绝）如实回退源几何并标 `fallback: true`，
 * 绝不产一份空网格冒充低模。
 */

import { contentAddressKey, contentDigestOfBytes, CONTENT_BUILDERS } from "../cache/contentAddress.js";
import { planarSimplify, type PlanarSimplifyDelimit } from "./planarSimplify.js";
import { simplifyMesh } from "./simplifyExecute.js";

export const LOD_CHAIN_SCHEMA = "LodChain/v1" as const;

/** 档位折减器：`collapse` = QEM 塌边（历史，逐位不变）；`planar` = 共面平面融并（保轮廓，适合盒 / 墙 / 屋面平整件）。 */
export type LodChainSimplifierMode = "collapse" | "planar";

/** `mode: 'planar'` 的档位参数。 */
export interface LodChainPlanarDecl {
  /** 共面角容差（度），缺省 2。 */
  readonly angleLimitDeg?: number;
  /** 分隔约束（材质槽 / 硬边 / UV 缝）。 */
  readonly delimit?: PlanarSimplifyDelimit;
}

export interface LodChainTierDecl {
  /** 层号：0 最精细，递增变粗。 */
  readonly level: number;
  /** 层级名（high / medium / low 或自定义）。 */
  readonly name: string;
  /** 相对源几何的三角密度（0, 1]；level 0 必须为 1。 */
  readonly density: number;
  /** 切到本层的相机距离阈值（米）；level 0 必须为 0。 */
  readonly switchDistance: number;
  /** 折减器（缺省 `'collapse'` = 历史 QEM 塌边，未声明时产物逐位不变）。 */
  readonly mode?: LodChainSimplifierMode;
  /** `mode: 'planar'` 的参数；其它 mode 忽略。 */
  readonly planar?: LodChainPlanarDecl;
}

/** 缺省三档：高保真 → 半密度（30 m）→ 四分之一密度（70 m）。 */
export const DEFAULT_LOD_CHAIN_TIERS: readonly LodChainTierDecl[] = Object.freeze([
  Object.freeze({ level: 0, name: "high", density: 1, switchDistance: 0 }),
  Object.freeze({ level: 1, name: "medium", density: 0.5, switchDistance: 30 }),
  Object.freeze({ level: 2, name: "low", density: 0.25, switchDistance: 70 }),
]);

/** LOD 源几何（裸数组，属性按顶点对齐）。 */
export interface LodChainSource {
  readonly positions: ArrayLike<number>;
  readonly indices: ArrayLike<number>;
  readonly normals?: ArrayLike<number> | null;
  readonly uvs?: ArrayLike<number> | null;
  readonly colors?: ArrayLike<number> | null;
}

export interface LodChainLevel {
  readonly level: number;
  readonly name: string;
  readonly density: number;
  readonly switchDistance: number;
  /** 本层目标三角数（按密度折算；level 0 = 源三角数）。 */
  readonly targetTriangles: number;
  readonly positions: Float32Array;
  readonly normals: Float32Array;
  readonly uvs: Float32Array | null;
  readonly colors: Float32Array | null;
  readonly indices: Uint32Array;
  readonly vertexCount: number;
  readonly triangleCount: number;
  readonly reachedTarget: boolean;
  readonly collapsedEdges: number;
  readonly rejectedCollapses: number;
  /** true = 折减不可行，原样回退源几何（不是产出了一份低模）。 */
  readonly fallback: boolean;
  /** 本层实际折减器（仅在档位显式声明 `mode` 时写出；未声明 = 历史 collapse，字段缺省以保逐位不变）。 */
  readonly mode?: LodChainSimplifierMode;
}

export interface LodChain {
  readonly schema: typeof LOD_CHAIN_SCHEMA;
  readonly builderVersion: string;
  /** 源几何内容摘要（SHA-256 hex）。 */
  readonly sourceHash: string;
  readonly sourceTriangles: number;
  readonly tiers: readonly LodChainTierDecl[];
  readonly levels: readonly LodChainLevel[];
}

export interface BuildLodChainOptions {
  /** 档位表；缺省 `DEFAULT_LOD_CHAIN_TIERS`。 */
  readonly tiers?: readonly LodChainTierDecl[];
  /** 生成器版本；缺省 `CONTENT_BUILDERS["lod-chain"]`。 */
  readonly builderVersion?: string;
}

/** 校验档位表；返回问题列表（空数组 = 合法）。 */
export function validateLodChainTiers(tiers: readonly LodChainTierDecl[]): string[] {
  const issues: string[] = [];
  if (!Array.isArray(tiers) || tiers.length === 0) return ["档位表不能为空"];
  const seenLevels = new Set<number>();
  const seenDistances = new Set<number>();
  for (const tier of tiers) {
    if (!Number.isInteger(tier.level) || tier.level < 0) {
      issues.push(`层号必须是非负整数: ${String(tier.level)}`);
    } else if (seenLevels.has(tier.level)) {
      issues.push(`层号重复: ${tier.level}`);
    } else {
      seenLevels.add(tier.level);
    }
    if (typeof tier.name !== "string" || tier.name.trim() === "") {
      issues.push(`层 ${String(tier.level)} 的 name 不能为空`);
    }
    if (!Number.isFinite(tier.density) || tier.density <= 0 || tier.density > 1) {
      issues.push(`层 ${String(tier.level)} 的 density 必须落在 (0, 1]，实际: ${String(tier.density)}`);
    }
    if (!Number.isFinite(tier.switchDistance) || tier.switchDistance < 0) {
      issues.push(`层 ${String(tier.level)} 的 switchDistance 必须是非负有限数`);
    } else if (seenDistances.has(tier.switchDistance)) {
      issues.push(`switchDistance 重复: ${tier.switchDistance}`);
    } else {
      seenDistances.add(tier.switchDistance);
    }
  }
  const sorted = [...tiers].sort((a, b) => a.level - b.level);
  const nearest = sorted[0];
  if (nearest && nearest.level !== 0) issues.push("必须存在 level 0 的源档");
  if (nearest && nearest.switchDistance !== 0) issues.push("level 0 的 switchDistance 必须为 0");
  if (nearest && nearest.density !== 1) issues.push("level 0 的 density 必须为 1");
  for (let i = 1; i < sorted.length; i += 1) {
    const prev = sorted[i - 1] as LodChainTierDecl;
    const cur = sorted[i] as LodChainTierDecl;
    if (cur.switchDistance <= prev.switchDistance) {
      issues.push(`层号越大 switchDistance 必须严格递增: level ${cur.level} (${cur.switchDistance}) ≤ level ${prev.level} (${prev.switchDistance})`);
    }
    if (cur.density > prev.density) {
      issues.push(`层号越大 density 不能更大: level ${cur.level} (${cur.density}) > level ${prev.level} (${prev.density})`);
    }
  }
  for (const tier of tiers) {
    if (tier.mode !== undefined && tier.mode !== "collapse" && tier.mode !== "planar") {
      issues.push(`层 ${String(tier.level)} 的 mode 只支持 "collapse" | "planar"，实际: ${String(tier.mode)}`);
    }
    if (tier.planar !== undefined) {
      if (typeof tier.planar !== "object" || tier.planar === null) {
        issues.push(`层 ${String(tier.level)} 的 planar 应为对象`);
      } else {
        const a = tier.planar.angleLimitDeg;
        if (a !== undefined && (!Number.isFinite(a) || a <= 0 || a > 90)) {
          issues.push(`层 ${String(tier.level)} 的 planar.angleLimitDeg 必须落在 (0, 90]，实际: ${String(a)}`);
        }
        const d = tier.planar.delimit;
        if (d !== undefined) {
          for (const key of ["material", "sharp", "uvSeam"] as const) {
            if (d[key] !== undefined && typeof d[key] !== "boolean") {
              issues.push(`层 ${String(tier.level)} 的 planar.delimit.${key} 应为 boolean`);
            }
          }
        }
      }
    }
  }
  return issues;
}

/** 顶点域 uv → 逐角 uv（平面融并内核吃角点域，与 ModelMesh.uvs 同口径）。 */
function cornerUvsFromVertexUvs(uvs: Float32Array, indices: Uint32Array): Float32Array {
  const out = new Float32Array(indices.length * 2);
  for (let c = 0; c < indices.length; c++) {
    const v = indices[c] as number;
    out[c * 2] = uvs[v * 2] as number;
    out[c * 2 + 1] = uvs[v * 2 + 1] as number;
  }
  return out;
}

function normalizeTiers(tiers: readonly LodChainTierDecl[] | undefined): readonly LodChainTierDecl[] {
  const resolved = tiers ?? DEFAULT_LOD_CHAIN_TIERS;
  const issues = validateLodChainTiers(resolved);
  if (issues.length > 0) throw new Error(`LodChain: 档位表非法（${issues.join("；")}）`);
  return [...resolved].sort((a, b) => a.level - b.level);
}

/** 源几何内容摘要：所有属性数组按固定顺序拼字节后 SHA-256。 */
export function lodChainSourceHash(source: LodChainSource): string {
  const positions = Float32Array.from(source.positions);
  const indices = Uint32Array.from(source.indices);
  const chunks: Array<Uint8Array | Float32Array | Uint32Array> = [positions, indices];
  if (source.uvs) chunks.push(Float32Array.from(source.uvs));
  if (source.colors) chunks.push(Float32Array.from(source.colors));
  return contentDigestOfBytes(...chunks);
}

/**
 * 生成 LOD 链。同输入 → 同输出（确定性；`simplifyMesh` 无随机源）。
 *
 * @param source 源几何（positions / indices 必填，长度须为 3 的倍数）。
 * @param options 档位表与生成器版本。
 */
export function buildLodChain(source: LodChainSource, options: BuildLodChainOptions = {}): LodChain {
  const positions = Float32Array.from(source.positions);
  const indices = Uint32Array.from(source.indices);
  if (positions.length % 3 !== 0) throw new Error(`LodChain: positions 长度必须是 3 的倍数: ${positions.length}`);
  if (indices.length % 3 !== 0) throw new Error(`LodChain: indices 长度必须是 3 的倍数: ${indices.length}`);
  const vertexCount = positions.length / 3;
  const uvs = source.uvs ? Float32Array.from(source.uvs) : null;
  const colors = source.colors ? Float32Array.from(source.colors) : null;
  const normalsIn = source.normals ? Float32Array.from(source.normals) : null;
  if (uvs && uvs.length !== vertexCount * 2) throw new Error(`LodChain: uvs 长度必须等于顶点数 × 2: ${uvs.length}`);
  if (colors && colors.length !== vertexCount * 3) throw new Error(`LodChain: colors 长度必须等于顶点数 × 3: ${colors.length}`);
  if (normalsIn && normalsIn.length !== vertexCount * 3) throw new Error(`LodChain: normals 长度必须等于顶点数 × 3: ${normalsIn.length}`);

  const tiers = normalizeTiers(options.tiers);
  const builderVersion = options.builderVersion ?? CONTENT_BUILDERS["lod-chain"];
  const sourceTriangles = indices.length / 3;
  const sourceHash = lodChainSourceHash({ positions, indices, uvs, colors });

  const levels: LodChainLevel[] = [];
  for (const tier of tiers) {
    if (tier.level === 0 || tier.density >= 1) {
      levels.push({
        level: tier.level,
        name: tier.name,
        density: tier.density,
        switchDistance: tier.switchDistance,
        targetTriangles: sourceTriangles,
        positions,
        normals: normalsIn ?? new Float32Array(0),
        uvs,
        colors,
        indices,
        vertexCount,
        triangleCount: sourceTriangles,
        reachedTarget: true,
        collapsedEdges: 0,
        rejectedCollapses: 0,
        fallback: false,
      });
      continue;
    }

    const targetTriangles = Math.max(4, Math.round(sourceTriangles * tier.density));
    if (sourceTriangles <= targetTriangles) {
      levels.push({
        level: tier.level,
        name: tier.name,
        density: tier.density,
        switchDistance: tier.switchDistance,
        targetTriangles,
        positions,
        normals: normalsIn ?? new Float32Array(0),
        uvs,
        colors,
        indices,
        vertexCount,
        triangleCount: sourceTriangles,
        reachedTarget: true,
        collapsedEdges: 0,
        rejectedCollapses: 0,
        fallback: true,
      });
      continue;
    }

    if (tier.mode === "planar") {
      // 平面融并档：只消去共面簇内的内部 / 共线顶点并重三角化，保留顶点位置不动（轮廓不降）。
      const cornerUvs = uvs !== null ? cornerUvsFromVertexUvs(uvs, indices) : null;
      const planar = planarSimplify(
        { positions, indices, uvs: cornerUvs },
        {
          targetTriangles,
          ...(tier.planar?.angleLimitDeg !== undefined ? { angleLimitDeg: tier.planar.angleLimitDeg } : {}),
          ...(tier.planar?.delimit !== undefined ? { delimit: tier.planar.delimit } : {}),
        },
      );
      let outUvs: Float32Array | null = null;
      if (uvs !== null) {
        outUvs = new Float32Array(planar.stats.verticesAfter * 2);
        for (let i = 0; i < planar.stats.verticesAfter; i++) {
          const src = planar.vertexSource[i] as number;
          outUvs[i * 2] = uvs[src * 2] as number;
          outUvs[i * 2 + 1] = uvs[src * 2 + 1] as number;
        }
      }
      let outColors: Float32Array | null = null;
      if (colors !== null) {
        outColors = new Float32Array(planar.stats.verticesAfter * 3);
        for (let i = 0; i < planar.stats.verticesAfter; i++) {
          const src = planar.vertexSource[i] as number;
          outColors[i * 3] = colors[src * 3] as number;
          outColors[i * 3 + 1] = colors[src * 3 + 1] as number;
          outColors[i * 3 + 2] = colors[src * 3 + 2] as number;
        }
      }
      if (planar.stats.trianglesAfter === 0) {
        levels.push({
          level: tier.level,
          name: tier.name,
          density: tier.density,
          switchDistance: tier.switchDistance,
          targetTriangles,
          positions,
          normals: normalsIn ?? new Float32Array(0),
          uvs,
          colors,
          indices,
          vertexCount,
          triangleCount: sourceTriangles,
          reachedTarget: false,
          collapsedEdges: 0,
          rejectedCollapses: 0,
          fallback: true,
          mode: tier.mode,
        });
        continue;
      }
      levels.push({
        level: tier.level,
        name: tier.name,
        density: tier.density,
        switchDistance: tier.switchDistance,
        targetTriangles,
        positions: planar.positions,
        normals: planar.normals,
        uvs: outUvs,
        colors: outColors,
        indices: planar.indices,
        vertexCount: planar.stats.verticesAfter,
        triangleCount: planar.stats.trianglesAfter,
        reachedTarget: planar.stats.reachedTarget,
        collapsedEdges: 0,
        rejectedCollapses: 0,
        fallback: false,
        mode: tier.mode,
      });
      continue;
    }

    const simplified = simplifyMesh(
      { positions, indices, uvs, colors },
      { targetTriangles },
    );
    if (simplified.triangleCount === 0 || simplified.indices.length === 0) {
      // 折不动：如实回退源几何，不让空网格冒充低模。
      levels.push({
        level: tier.level,
        name: tier.name,
        density: tier.density,
        switchDistance: tier.switchDistance,
        targetTriangles,
        positions,
        normals: normalsIn ?? new Float32Array(0),
        uvs,
        colors,
        indices,
        vertexCount,
        triangleCount: sourceTriangles,
        reachedTarget: false,
        collapsedEdges: 0,
        rejectedCollapses: simplified.rejectedCollapses,
        fallback: true,
      });
      continue;
    }

    levels.push({
      level: tier.level,
      name: tier.name,
      density: tier.density,
      switchDistance: tier.switchDistance,
      targetTriangles,
      positions: simplified.positions,
      normals: simplified.normals,
      uvs: simplified.uvs,
      colors: simplified.colors,
      indices: simplified.indices,
      vertexCount: simplified.vertexCount,
      triangleCount: simplified.triangleCount,
      reachedTarget: simplified.reachedTarget,
      collapsedEdges: simplified.collapsedEdges,
      rejectedCollapses: simplified.rejectedCollapses,
      fallback: false,
      ...(tier.mode !== undefined ? { mode: tier.mode } : {}),
    });
  }

  return {
    schema: LOD_CHAIN_SCHEMA,
    builderVersion,
    sourceHash,
    sourceTriangles,
    tiers,
    levels,
  };
}

/**
 * LOD 链的内容寻址键：构建期（SceneBake 预烘）与运行时（Worker 按需生成）用同一函数，
 * 键 = f(源几何摘要, 档位表, 生成器版本)。相同源 + 相同档位 + 相同版本 → 相同键。
 */
export function lodChainContentKey(
  source: Pick<LodChainSource, "positions" | "indices" | "uvs" | "colors">,
  options: BuildLodChainOptions = {},
): string {
  const tiers = normalizeTiers(options.tiers);
  return contentAddressKey({
    kind: "lod-chain",
    input: lodChainSourceHash(source),
    params: { tiers },
    builderVersion: options.builderVersion ?? CONTENT_BUILDERS["lod-chain"],
  });
}

/** 按相机距离选层：取 switchDistance ≤ distance 的最粗一层（level 0 恒可选）。 */
export function lodLevelAtDistance(
  tiers: readonly Pick<LodChainTierDecl, "level" | "switchDistance">[],
  distance: number,
): number {
  let level = 0;
  let bestDistance = -1;
  for (const tier of tiers) {
    if (tier.switchDistance <= distance && tier.switchDistance >= bestDistance) {
      if (!(tier.switchDistance === bestDistance && tier.level < level)) {
        bestDistance = tier.switchDistance;
        level = tier.level;
      }
    }
  }
  return level;
}
/**
 * 预烘 LOD 链产物（LodChainArtifact/v1）—— 构建期把 SceneBake 已产出的低模档
 * 整理成运行时 `RuntimeModelSpec.lods[]` 可直接消费的清单。
 *
 * 口径对齐（与运行时 `LodChain/v1` 共用）：
 * - 同一套档位语义：level 0 = 源档（density 1，switchDistance 0），level ≥ 1 = 低模档；
 * - 同一 builderVersion（`CONTENT_BUILDERS["lod-chain"]`）与同一 `contentAddressKey` 算法；
 * - 运行时预烘层级（GLB 变体）与运行时按需生成层级（Worker 内 `buildLodChainBundle`）
 *   在管理器里二选一：有预烘产物走预烘（不重算），没有才现场生成。
 *
 * 位置：`SceneBake/src/compose/lodChainArtifact.ts`。
 */

import { basename } from "node:path";
import { CONTENT_BUILDERS, DEFAULT_LOD_CHAIN_TIERS, contentAddressKey } from "scene-framework";
import type { LodDescriptor } from "./lod.js";

export const LOD_CHAIN_ARTIFACT_SCHEMA = "LodChainArtifact/v1" as const;

export interface LodChainArtifactTier {
  readonly level: number;
  readonly name: string;
  readonly density: number;
  /** 相机距离 ≥ 该值切到本层（米）。 */
  readonly switchDistance: number;
  readonly triangleCount: number | null;
  readonly glbSha256: string | null;
  /** 低模 GLB 文件名（与主 GLB 同目录发布）；源档为 null（就是主 GLB）。 */
  readonly file: string | null;
  readonly status: string;
}

export interface LodChainArtifact {
  readonly schema: typeof LOD_CHAIN_ARTIFACT_SCHEMA;
  readonly builderVersion: string;
  readonly asset: string;
  readonly sourceSha256: string;
  readonly sourceTriangles: number;
  readonly key: string;
  readonly tiers: readonly LodChainArtifactTier[];
}

export interface BuildLodChainArtifactInput {
  readonly asset: string;
  readonly sourceSha256: string;
  readonly sourceTriangles: number;
  readonly lod: LodDescriptor;
  /** 档位名 → 低模 GLB 绝对路径（bake 段 lodFiles）。 */
  readonly lodFiles?: Readonly<Record<string, string>>;
}

function switchDistanceOf(level: number): number {
  const declared = DEFAULT_LOD_CHAIN_TIERS.find((tier) => tier.level === level);
  if (declared) return declared.switchDistance;
  const last = DEFAULT_LOD_CHAIN_TIERS[DEFAULT_LOD_CHAIN_TIERS.length - 1]!;
  return last.switchDistance + (level - last.level) * 40;
}

export function buildLodChainArtifact(input: BuildLodChainArtifactInput): LodChainArtifact {
  const tiers: LodChainArtifactTier[] = input.lod.tiers.map((tier, index) => {
    const level = index;
    const isSource = level === 0;
    const filePath = input.lodFiles?.[tier.name];
    return {
      level,
      name: tier.name,
      density: tier.density,
      switchDistance: switchDistanceOf(level),
      triangleCount: isSource ? input.sourceTriangles : tier.built?.triangleCount ?? null,
      glbSha256: isSource ? input.sourceSha256 : tier.products.glbSha256,
      file: isSource ? null : filePath
        ? basename(filePath)
        : tier.products.glbSha256
          ? `${input.asset}.lod${level}.glb`
          : null,
      status: tier.status,
    };
  });

  const key = contentAddressKey({
    kind: "lod-chain",
    input: input.sourceSha256,
    params: {
      scope: "prebaked-tiers",
      tiers: tiers.map((tier) => ({ level: tier.level, name: tier.name, density: tier.density, switchDistance: tier.switchDistance })),
    },
    builderVersion: CONTENT_BUILDERS["lod-chain"],
  });

  return {
    schema: LOD_CHAIN_ARTIFACT_SCHEMA,
    builderVersion: CONTENT_BUILDERS["lod-chain"],
    asset: input.asset,
    sourceSha256: input.sourceSha256,
    sourceTriangles: input.sourceTriangles,
    key,
    tiers,
  };
}

/** 预烘清单 → 运行时 `RuntimeModelSpec.lods[]`（跳过没有二进制的档位，绝不拿源档冒充低模）。 */
export function lodChainArtifactRuntimeLods(
  artifact: LodChainArtifact,
  baseUrl: string,
): { readonly level: number; readonly url: string; readonly triangles: number; readonly switchDistance: number; readonly key: string }[] {
  const prefix = baseUrl.replace(/\/+$/, "");
  const out = [];
  for (const tier of artifact.tiers) {
    if (tier.level === 0 || !tier.file || tier.triangleCount === null) continue;
    out.push({
      level: tier.level,
      url: `${prefix}/${tier.file}`,
      triangles: tier.triangleCount,
      switchDistance: tier.switchDistance,
      key: artifact.key,
    });
  }
  return out;
}
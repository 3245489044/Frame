/**
 * 渲染元数据派生（通用）：从落件标签聚合实例化 / 合批 / LOD 提示与阴影统计。
 *
 * 内核只认注入的「落件标签」与「地块中心」，不认具体场景对象或地块类型：
 * - 合批键 = `风格:材质族`，同键构件共享材质通道 / 图集批次；
 * - LOD 档位按地块中心到场心距离分档（阈值由调用方给定）；
 * - 缺材质族的件归 `neutral`，不伪造具体材质。
 */

export interface RenderMetadataRules {
  /** 近景 LOD 距离上限（米）：超过降入 mid。 */
  readonly lodNearMaxDistanceM: number;
  /** 中景 LOD 距离上限（米）：超过降入 far。 */
  readonly lodMidMaxDistanceM: number;
}

export const DEFAULT_RENDER_METADATA_RULES: RenderMetadataRules = {
  lodNearMaxDistanceM: 45,
  lodMidMaxDistanceM: 100,
};

export type RenderLodTier = 'near' | 'mid' | 'far';

export interface RenderBatchMetadata {
  readonly key: string;
  readonly style?: string;
  readonly materialFamily: string;
  readonly instances: number;
  readonly uniqueModels: number;
  readonly triangles: number;
}

export interface LotRenderMetadata {
  readonly lotId: string;
  readonly style?: string;
  readonly distanceM: number;
  readonly lodTier: RenderLodTier;
  readonly instances: number;
  readonly uniqueModels: number;
  readonly triangles: number;
  readonly shadowCasters: number;
  readonly materialFamilies: readonly string[];
  readonly batches: readonly RenderBatchMetadata[];
}

export interface SceneRenderMetadata {
  readonly lots: readonly LotRenderMetadata[];
  readonly batches: readonly RenderBatchMetadata[];
  readonly materialFamilies: readonly string[];
  readonly instances: number;
  readonly uniqueModels: number;
  readonly triangles: number;
  readonly lodCounts: Readonly<Record<RenderLodTier, number>>;
}

/** 单件落件标签：由调用方从场景对象参数中读取。 */
export interface RenderPropMeta {
  readonly buildingId: string;
  readonly style?: string;
  readonly modelId: string;
  readonly materialFamily: string;
  readonly triangles: number;
  readonly castsShadow: boolean;
}

/** 地块几何标签（中心点 + 风格）：由调用方从地块表读取。 */
export interface RenderLotMeta {
  readonly id: string;
  readonly style?: string;
  readonly centerX: number;
  readonly centerZ: number;
}

function compareCodeUnits(a: string, b: string): number {
  return a < b ? -1 : a > b ? 1 : 0;
}

function lodTierOf(distanceM: number, rules: RenderMetadataRules): RenderLodTier {
  if (distanceM <= rules.lodNearMaxDistanceM) return 'near';
  if (distanceM <= rules.lodMidMaxDistanceM) return 'mid';
  return 'far';
}

/** 从落件标签与地块表派生渲染元数据。 */
export function buildSceneRenderMetadata(
  props: readonly RenderPropMeta[],
  lots: readonly RenderLotMeta[],
  center: { readonly x: number; readonly z: number },
  rules: RenderMetadataRules = DEFAULT_RENDER_METADATA_RULES,
): SceneRenderMetadata {
  const lotById = new Map(lots.map((lot) => [lot.id, lot] as const));
  const lotAcc = new Map<string, {
    style: string;
    models: Set<string>;
    families: Set<string>;
    batches: Map<string, { style: string; family: string; instances: number; models: Set<string>; triangles: number }>;
    instances: number;
    triangles: number;
    shadowCasters: number;
  }>();
  const sceneBatches = new Map<string, { style: string; family: string; instances: number; models: Set<string>; triangles: number }>();
  const sceneModels = new Set<string>();
  const sceneFamilies = new Set<string>();
  let sceneInstances = 0;
  let sceneTriangles = 0;

  for (const prop of props) {
    const lotId = prop.buildingId;
    if (!lotId) continue;
    const lot = lotById.get(lotId);
    const style = prop.style ?? lot?.style ?? 'unknown';
    const modelId = prop.modelId;
    const family = prop.materialFamily.length > 0 ? prop.materialFamily : 'neutral';
    const triangles = Number.isFinite(prop.triangles) ? Math.max(0, prop.triangles) : 0;
    const castsShadow = prop.castsShadow === true;

    const acc = lotAcc.get(lotId) ?? {
      style,
      models: new Set<string>(),
      families: new Set<string>(),
      batches: new Map(),
      instances: 0,
      triangles: 0,
      shadowCasters: 0,
    };
    acc.models.add(modelId);
    acc.families.add(family);
    acc.instances += 1;
    acc.triangles += triangles;
    if (castsShadow) acc.shadowCasters += 1;
    const key = `${style}:${family}`;
    const lotBatch = acc.batches.get(key) ?? { style, family, instances: 0, models: new Set<string>(), triangles: 0 };
    lotBatch.instances += 1;
    lotBatch.models.add(modelId);
    lotBatch.triangles += triangles;
    acc.batches.set(key, lotBatch);
    lotAcc.set(lotId, acc);

    const sceneBatch = sceneBatches.get(key) ?? { style, family, instances: 0, models: new Set<string>(), triangles: 0 };
    sceneBatch.instances += 1;
    sceneBatch.models.add(modelId);
    sceneBatch.triangles += triangles;
    sceneBatches.set(key, sceneBatch);
    sceneModels.add(modelId);
    sceneFamilies.add(family);
    sceneInstances += 1;
    sceneTriangles += triangles;
  }

  const lotsMeta: LotRenderMetadata[] = [];
  const lodCounts: Record<RenderLodTier, number> = { near: 0, mid: 0, far: 0 };
  for (const [lotId, acc] of lotAcc) {
    const lot = lotById.get(lotId);
    const cx = lot ? lot.centerX : center.x;
    const cz = lot ? lot.centerZ : center.z;
    const distanceM = Math.hypot(cx - center.x, cz - center.z);
    const lodTier = lodTierOf(distanceM, rules);
    lodCounts[lodTier] += 1;
    const batches: RenderBatchMetadata[] = [...acc.batches.entries()]
      .sort(([a], [b]) => compareCodeUnits(a, b))
      .map(([key, batch]) => ({
        key,
        style: batch.style,
        materialFamily: batch.family,
        instances: batch.instances,
        uniqueModels: batch.models.size,
        triangles: batch.triangles,
      }));
    lotsMeta.push({
      lotId,
      style: acc.style,
      distanceM,
      lodTier,
      instances: acc.instances,
      uniqueModels: acc.models.size,
      triangles: acc.triangles,
      shadowCasters: acc.shadowCasters,
      materialFamilies: [...acc.families].sort(compareCodeUnits),
      batches,
    });
  }
  lotsMeta.sort((a, b) => compareCodeUnits(a.lotId, b.lotId));

  return {
    lots: lotsMeta,
    batches: [...sceneBatches.entries()]
      .sort(([a], [b]) => compareCodeUnits(a, b))
      .map(([key, batch]) => ({
        key,
        style: batch.style,
        materialFamily: batch.family,
        instances: batch.instances,
        uniqueModels: batch.models.size,
        triangles: batch.triangles,
      })),
    materialFamilies: [...sceneFamilies].sort(compareCodeUnits),
    instances: sceneInstances,
    uniqueModels: sceneModels.size,
    triangles: sceneTriangles,
    lodCounts,
  };
}
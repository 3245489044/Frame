/**
 * 候选评估与打分（通用纯函数）：
 * - `faceScore`：朝向正对参考点的方向分量；
 * - `affinityFromDistance` / `combineCandidateScore`：地形画像 + 朝向 + 簇亲和 + 邻栋净距合成得分。
 *
 * 权重、门槛与超限惩罚全部由调用方注入；不依赖地块类型、场地配置或随机源。
 */

/** 二维点（平面坐标）。 */
export interface SearchPoint {
  readonly x: number;
  readonly z: number;
}

/** 朝向得分：候选正面（单位方向）指向参考点的方向分量，-1..1；零向量按长度 1 兜底。 */
export function faceScore(candidate: SearchPoint, target: SearchPoint, front: SearchPoint): number {
  const dx = target.x - candidate.x;
  const dz = target.z - candidate.z;
  const len = Math.hypot(dx, dz) || 1;
  return (dx / len) * front.x + (dz / len) * front.z;
}

/** 归一化亲和度：距离 0 → 1（最贴合），达到参考半径 → 0；超出半径钳到 0。 */
export function affinityFromDistance(distance: number, referenceRadius: number): number {
  if (referenceRadius <= 0) return 1;
  return Math.max(0, 1 - distance / referenceRadius);
}

/** 地形画像最小视图（空洞缺省不参与）。 */
export interface CandidateTerrainFit {
  readonly drop: number;
  readonly fill: number;
  readonly cut: number;
}

/** 打分权重表。 */
export interface CandidateScoreWeights {
  readonly facing: number;
  readonly drop: number;
  readonly fill: number;
  readonly cut: number;
  readonly cluster: number;
  readonly gap: number;
}

/** 超硬门槛惩罚权重表。 */
export interface CandidateOverLimitPenalty {
  readonly drop: number;
  readonly fill: number;
}

/** 完整打分口径：权重 + 限制 + 超限惩罚。 */
export interface CandidateScoringSpec {
  readonly weights: CandidateScoreWeights;
  readonly overLimitPenalty: CandidateOverLimitPenalty;
  readonly dropLimit: number;
  readonly fillLimit: number;
}

export interface CandidateScoreInput {
  readonly fit: CandidateTerrainFit | null;
  readonly facing: number;
  readonly clusterAffinity?: number | null;
  readonly intraGap?: number | null;
  readonly gapRange?: { readonly min: number; readonly max: number } | null;
}

/**
 * 合成候选得分：
 * - 朝向正向加权，地形三项按权重扣减，超硬门槛再叠加惩罚；
 * - 簇亲和项（0–1）越近加分越多，null 记 0；
 * - 邻栋净距在区间内加 `gap` 权重，贴脸 / 发散按偏差线性扣分；
 * - 无地形时退回朝向 + 簇 + 净距项。
 */
export function combineCandidateScore(input: CandidateScoreInput, spec: CandidateScoringSpec): number {
  const { weights, overLimitPenalty, dropLimit, fillLimit } = spec;
  const clusterAffinity = input.clusterAffinity ?? null;
  const intraGap = input.intraGap ?? null;
  const gapRange = input.gapRange ?? null;
  const clusterTerm = clusterAffinity === null ? 0 : clusterAffinity * weights.cluster;
  let gapTerm = 0;
  if (intraGap !== null && gapRange) {
    if (intraGap < gapRange.min) {
      gapTerm = -(gapRange.min - intraGap) * weights.gap;
    } else if (intraGap > gapRange.max) {
      gapTerm = -(intraGap - gapRange.max) * weights.gap;
    } else {
      gapTerm = weights.gap;
    }
  }
  const fit = input.fit;
  if (!fit) return input.facing * weights.facing + clusterTerm + gapTerm;
  const overDrop = Math.max(0, fit.drop - dropLimit);
  const overFill = Math.max(0, fit.fill - fillLimit);
  return (
    input.facing * weights.facing +
    clusterTerm +
    gapTerm -
    fit.drop * weights.drop -
    fit.fill * weights.fill -
    fit.cut * weights.cut -
    overDrop * overLimitPenalty.drop -
    overFill * overLimitPenalty.fill
  );
}

/** 世界米 → 格坐标；取整方式由调用方决定（退让用 ceil/floor，落位用 round）。 */
export function worldToCell(value: number, cell: number, round: 'ceil' | 'floor' | 'round'): number {
  if (cell <= 0) return 0;
  return Math[round](value / cell);
}

/** 格坐标 → 世界米（格左沿 / 格中心口径由调用点格号决定）。 */
export function cellToWorld(cellIndex: number, cell: number): number {
  return cellIndex * cell;
}
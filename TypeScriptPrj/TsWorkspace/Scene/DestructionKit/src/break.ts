import { primary } from 'engine-core-ts';
import type { Island } from './island.js';
import { cellSizeM, materialOf, type CellRef, type DestructionProfile, type Vec3 } from './types.js';

export interface ImpactLocal {
  /** 命中点（目标局部米）。 */
  readonly pointM: Vec3;
  readonly normal: Vec3;
  /** 攻击伤害值（与材质 breakDamage 同一量纲）。 */
  readonly damage: number;
  /** 穿透系数（子弹/爆炸各有取值，>0）。 */
  readonly penetration: number;
  /** 确定性随机种子（碎片与切块共用）。 */
  readonly seed: number;
  /** 覆盖开洞半径，缺省按 profile 换算。 */
  readonly radiusM?: number;
}

/** 伤害 → 开洞半径。至少覆盖命中格，最多 maxCarveRadiusM。 */
export function carveRadius(profile: DestructionProfile, damage: number): number {
  const cellM = cellSizeM(profile);
  const raw = damage * profile.carveRadiusPerDamage;
  return Math.min(profile.maxCarveRadiusM, Math.max(cellM * 1.5, raw));
}

/**
 * 破坏判据（局部能量形式）：E = damage × penetration × falloff(d)。
 * 与 C# `BreakCriterion` 同构，但阈值由材质表给出，不依赖 1cm 格假设。
 */
export function cellEnergy(impact: ImpactLocal, radiusM: number, distanceM: number): number {
  const t = distanceM / radiusM;
  const falloff = Math.max(0, 1 - t * t);
  return impact.damage * Math.max(0.05, impact.penetration) * falloff;
}

/** 收集命中球内所有应当被击穿的实心格（自动钳制到岛范围、天然去重）。 */
export function collectBreakCells(island: Island, impact: ImpactLocal): CellRef[] {
  const profile = island.profile;
  const cellM = island.cellM;
  const radius = impact.radiusM ?? carveRadius(profile, impact.damage);
  const center = island.cellAtLocalM(impact.pointM);

  const span = Math.ceil(radius / cellM) + 1;
  const out: CellRef[] = [];
  for (let i = center.i - span; i <= center.i + span; i++) {
    for (let j = center.j - span; j <= center.j + span; j++) {
      for (let k = center.k - span; k <= center.k + span; k++) {
        if (!island.isSolid(i, j, k)) continue;
        const cellMin = island.cellOriginM(i, j, k);
        const cellMax = {
          x: cellMin.x + cellM,
          y: cellMin.y + cellM,
          z: cellMin.z + cellM,
        };
        // 到格盒的距离：命中点所在格距离为 0（整格吃满伤害），其余按面距衰减。
        const dx = Math.max(cellMin.x - impact.pointM.x, 0, impact.pointM.x - cellMax.x);
        const dy = Math.max(cellMin.y - impact.pointM.y, 0, impact.pointM.y - cellMax.y);
        const dz = Math.max(cellMin.z - impact.pointM.z, 0, impact.pointM.z - cellMax.z);
        const distance = Math.sqrt(dx * dx + dy * dy + dz * dz);
        if (distance > radius) continue;

        const material = materialOf(profile, primary(island.read(i, j, k)));
        if (!material) continue;
        if (cellEnergy(impact, radius, distance) >= material.breakDamage) out.push({ i, j, k });
      }
    }
  }
  return out;
}

/**
 * 贴片（decal / trace）分批计划：把"声明式站点"压成"一次掩膜＋一次 draw call"的批次。
 *
 * 这一层只做纯数据与矩阵数学，不碰画布、不建材质、不加载贴图：
 * 掩膜怎么画、材质怎么调、贴图怎么缓存都归调用方（Three 适配层或产品渲染层）。
 *
 * 约定：
 * - 站点坐标就是表面坐标（地面 y=0、墙面写实际高度），抬升由 `lift` 统一给；
 * - 批次键 = 种类 + 变体 + 文字，同键同材质，变体缺省按坐标哈希散开。
 */

import * as THREE from 'three';

export type DecalSurface = 'ground' | 'wall';

export interface DecalSite {
  readonly kind: string;
  /** 世界坐标＝表面坐标：地面写 y=0，墙面写实际高度。 */
  readonly at: readonly [number, number, number];
  /** 宽 × 长（米）：地面沿世界 X/Z，墙面沿水平/竖直。 */
  readonly size: readonly [number, number];
  /** 贴面内旋转（弧度）。 */
  readonly yaw?: number;
  /** 0..1 覆盖强度，落到实例色；1 为原色。 */
  readonly strength?: number;
  /** 漆字/贴图文字内容（装饰类站点可缺省）。 */
  readonly text?: string;
  /** 纹理变体；缺省按坐标哈希，同一张贴图不会被摆成一眼能认出的重复。 */
  readonly variant?: number;
  /** 覆盖贴面；缺省按种类自带的贴面。 */
  readonly surface?: DecalSurface;
}

/** 调用方给每种贴片声明的静态画像：至少要有贴面和变体数量。 */
export interface DecalProfile {
  readonly surface: DecalSurface;
  readonly variants: number;
}

export type DecalProfileTable<P extends DecalProfile> = Readonly<Record<string, P>>;

/** 统一抬升：站点坐标不必自带"防闪烁魔法数"。 */
export const DEFAULT_DECAL_LIFT = 0.012;

/** 批次键：同键合批，跨键分材质。 */
export function decalKey(kind: string, variant: number, text?: string): string {
  return `${kind}|${variant}|${text ?? ''}`;
}

/** 变体：显式值先按变体数取模；缺省按坐标散开，不同位置不会拿到同一张掩膜。 */
export function decalVariant(site: DecalSite, profile: DecalProfile): number {
  const variants = Math.max(1, profile.variants);
  if (site.variant !== undefined) return ((site.variant % variants) + variants) % variants;
  const [x, , z] = site.at;
  return Math.abs(Math.round(x * 7.31 + z * 13.17) * 2654435761) % variants;
}

/**
 * 分批计划（纯函数）：同一批＝一张掩膜＋一个材质＝一次 draw call。
 * 单列导出是为了能在无 DOM 的测试里验证"站点 → 批次"这一步。
 */
export function groupDecals<S extends DecalSite, P extends DecalProfile>(
  sites: readonly S[],
  profiles: DecalProfileTable<P>,
): ReadonlyMap<string, S[]> {
  const batches = new Map<string, S[]>();
  for (const site of sites) {
    const profile = profiles[site.kind];
    if (!profile) continue;
    const key = decalKey(site.kind, decalVariant(site, profile), site.text);
    const batch = batches.get(key);
    if (batch) batch.push(site);
    else batches.set(key, [site]);
  }
  return batches;
}

const _position = new THREE.Vector3();
const _quaternion = new THREE.Quaternion();
const _scale = new THREE.Vector3();
const _euler = new THREE.Euler();

/** 站点 → 实例矩阵：地面翻平后绕法线转，墙面绕 Y 转并按法线抬升。 */
export function decalInstanceMatrix(
  site: DecalSite,
  profile: DecalProfile,
  lift: number,
  target: THREE.Matrix4,
): void {
  const surface = site.surface ?? profile.surface;
  const yaw = site.yaw ?? 0;
  const [x, y, z] = site.at;
  if (surface === 'ground') {
    // 与历史实现同序（XYZ 欧拉、先翻平再绕法线转），避免重构后朝向漂移。
    _euler.set(-Math.PI / 2, 0, yaw);
    _position.set(x, y + lift, z);
  } else {
    _euler.set(0, yaw, 0);
    _position.set(x + Math.sin(yaw) * lift, y, z + Math.cos(yaw) * lift);
  }
  _quaternion.setFromEuler(_euler);
  _scale.set(site.size[0], site.size[1], 1);
  target.compose(_position, _quaternion, _scale);
}

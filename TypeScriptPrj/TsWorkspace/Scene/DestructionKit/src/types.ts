import type { VoxelValue } from 'engine-core-ts';

/** 三维向量（米，局部坐标；不引入 THREE）。 */
export interface Vec3 {
  readonly x: number;
  readonly y: number;
  readonly z: number;
}

export function vec3(x: number, y: number, z: number): Vec3 {
  return { x, y, z };
}

export function addVec3(a: Vec3, b: Vec3): Vec3 {
  return { x: a.x + b.x, y: a.y + b.y, z: a.z + b.z };
}

export function scaleVec3(a: Vec3, s: number): Vec3 {
  return { x: a.x * s, y: a.y * s, z: a.z * s };
}

export function distanceVec3(a: Vec3, b: Vec3): number {
  const dx = a.x - b.x;
  const dy = a.y - b.y;
  const dz = a.z - b.z;
  return Math.sqrt(dx * dx + dy * dy + dz * dz);
}

/** 岛内局部格坐标（整数下标，从 0 开始）。 */
export interface CellRef {
  readonly i: number;
  readonly j: number;
  readonly k: number;
}

export function cellRef(i: number, j: number, k: number): CellRef {
  return { i, j, k };
}

/** 局部轴对齐包围盒（米）。 */
export interface AabbM {
  readonly min: Vec3;
  readonly max: Vec3;
}

/** 材质分层：从所属盒体顶面往下 depthM 米以内使用 node。按 depthM 升序排列。 */
export interface LayerSpec {
  readonly depthM: number;
  readonly node: number;
}

/** 解析基底的基本单元：一个轴对齐盒体，可带分层材质。 */
export interface BoxPart {
  readonly min: Vec3;
  readonly max: Vec3;
  readonly node: number;
  readonly layers?: readonly LayerSpec[];
}

/** 解析基底描述：若干盒体的并集（后写的盒体覆盖先写的）。 */
export interface BoxShape {
  readonly parts: readonly BoxPart[];
}

/** 破坏材质：节点 id 复用 engine-core-ts 的 node id，kit 只携带表现与强度。 */
export interface CellMaterial {
  /** engine-core-ts 的 block node id（0 保留给 air）。 */
  readonly node: number;
  /** 0xRRGGBB，顶点色使用。 */
  readonly color: number;
  /** 相对密度，用于碎片质量；1 表示基准。 */
  readonly density: number;
  /** 击穿一个格所需的能量阈值（能量 = 伤害 × 穿透 × 距离衰减）。 */
  readonly breakDamage: number;
  readonly label?: string;
}

export interface DestructionProfile {
  /** 格边长（厘米）。默认 5。 */
  readonly cellCm: number;
  readonly materials: readonly CellMaterial[];
  /** 每点伤害换算的开洞半径（米）。 */
  readonly carveRadiusPerDamage: number;
  /** 开洞半径上限（米）。 */
  readonly maxCarveRadiusM: number;
  /** 单次破坏最多的碎块数。 */
  readonly fragmentMax: number;
  /** L0 记录级生命值；未提供时默认 100。 */
  readonly recordHp?: number;
  /** L0 整件消失时程序化切块的数量；未提供时默认 6。 */
  readonly recordFragments?: number;
  /** 是否在开洞后跑支撑洪泛（默认 false，由调用方显式触发）。 */
  readonly autoSupport?: boolean;
}

/** 解析基底采样器：按岛内格下标返回体素值（无编辑时的真值）。 */
export interface BaseSampler {
  sample(i: number, j: number, k: number): VoxelValue;
  /** 该基底下实占格数（用于挂载前的预算判断）；未知时返回 undefined。 */
  solidCellCount?(): number;
}

/** 一块可被局部计算的矩阵（叶 = 岛）。尺寸与原点由挂载方给出，格下标从 0 开始。 */
export interface TileDesc {
  readonly id: string;
  /** 三轴格数。 */
  readonly size: readonly [number, number, number];
  /** 格 (0,0,0) 的最小角在目标局部坐标中的位置（米）。 */
  readonly originM: Vec3;
  readonly base: BaseSampler;
}

export interface TargetDesc {
  readonly id: string;
  readonly tier: 'record' | 'carve';
  /** L0 整件消失时的切块范围（目标局部米）。 */
  readonly boundsM: AabbM;
  readonly profile: DestructionProfile;
  /** L1 的叶列表；缺省且 tier=carve 视为非法。 */
  readonly tiles?: readonly TileDesc[];
}

export function materialOf(profile: DestructionProfile, node: number): CellMaterial | undefined {
  for (const m of profile.materials) {
    if (m.node === node) return m;
  }
  return undefined;
}

export function cellSizeM(profile: DestructionProfile): number {
  return profile.cellCm / 100;
}

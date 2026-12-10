/**
 * 实体句柄：一个 JS number，低 12 位版本号 + 高 18 位槽位索引。
 *
 * 与 C# 侧 `TConfig.ECS.Entity(int Id, int Version)` 同语义（同一槽位销毁后版本 +1，
 * 旧句柄自动失效），但不做成 { id, version } 对象——那会让每次查询多一次对象分配，
 * 而实体句柄是热路径上出现最频繁的值。
 *
 * 位宽取舍：18 位索引上限 262,143 个同时存在的槽位，12 位版本上限 4,096 次回收；
 * 合计 30 位，保证 `>>` / `&` 结果恒为非负，不会掉进 int32 符号位。
 */

export type Entity = number;

export const ENTITY_VERSION_BITS = 12;
export const ENTITY_VERSION_MASK = (1 << ENTITY_VERSION_BITS) - 1;
export const ENTITY_INDEX_BITS = 18;
export const ENTITY_INDEX_MASK = (1 << ENTITY_INDEX_BITS) - 1;

/** 空句柄：只用于"没有实体"的返回值，不是合法实体。 */
export const NULL_ENTITY: Entity = -1;

/** 槽位索引（0..262143）。 */
export function entityIndex(entity: Entity): number {
  return entity >>> ENTITY_VERSION_BITS;
}

/** 版本号（0..4095）。 */
export function entityVersion(entity: Entity): number {
  return entity & ENTITY_VERSION_MASK;
}

/** 由"槽位 + 版本"重新拼出句柄。 */
export function makeEntity(index: number, version: number): Entity {
  return (index << ENTITY_VERSION_BITS) | (version & ENTITY_VERSION_MASK);
}

/** 版本号自增（回收时用）；到顶后回绕到 0，不越出 12 位。 */
export function nextVersion(version: number): number {
  return (version + 1) & ENTITY_VERSION_MASK;
}

export function isNullEntity(entity: Entity): boolean {
  return entity === NULL_ENTITY || entity < 0;
}

/** 句柄是否落在合法位域内（不校验存活，存活由 World 用版本表判定）。 */
export function isValidHandle(entity: Entity): boolean {
  return Number.isInteger(entity) && entity >= 0 && entity <= 0x3fffffff;
}

export function entityToString(entity: Entity): string {
  if (isNullEntity(entity)) return 'Entity(none)';
  return `Entity(${entityIndex(entity)}:${entityVersion(entity)})`;
}

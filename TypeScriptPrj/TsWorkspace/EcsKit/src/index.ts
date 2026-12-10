/**
 * EcsKit —— 与 C# 侧 `BasicMethod/ECS` 同构的 TypeScript ECS 内核。
 *
 * 结构对照（详细表见 README）：
 *   Entity(id+version)      ↔  TConfig.ECS.Entity
 *   ComponentTypeId         ↔  ECS.Core.ComponentTypeId（这里改为进程内递增）
 *   ArchetypeSignature      ↔  ECS.Core.ArchetypeSignature（位集合 → 有序 id 集）
 *   Chunk(64 列式)           ↔  ECS.Core.Chunk
 *   Archetype               ↔  ECS.Core.Archetype
 *   World                   ↔  ECS.Core.EntityManager + ArchetypeManager
 *   EcsScheduler            ↔  ECS.Core.SystemManager
 *   Query All/Any/None      ↔  EntityQueryBuilder
 *   ChunkView               ↔  ChunkAccessor / ArchetypeQueryResult
 *
 * 用法：
 * ```ts
 * const Position = defineObject('Position', () => ({ x: 0, y: 0, z: 0 }));
 * const Velocity = defineObject('Velocity', () => ({ x: 0, y: 0, z: 0 }));
 * const world = new World();
 * const player = world.spawn(Position, Velocity);
 *
 * world.query(Position, Velocity).each((entity, pos, vel) => {
 *   pos.x += vel.x * dt;
 * });
 * ```
 */

export {
  NULL_ENTITY,
  ENTITY_INDEX_BITS,
  ENTITY_INDEX_MASK,
  ENTITY_VERSION_BITS,
  ENTITY_VERSION_MASK,
  entityIndex,
  entityToString,
  entityVersion,
  isNullEntity,
  isValidHandle,
  makeEntity,
  nextVersion,
} from './entity.js';
export type { Entity } from './entity.js';

export {
  componentById,
  componentCount,
  defineNumeric,
  defineObject,
  defineTag,
  findComponent,
} from './component.js';
export type {
  AnyComponentType,
  ComponentKind,
  ComponentTypeBase,
  NumFieldType,
  NumSchema,
  NumericComponentType,
  NumericValue,
  ObjectComponentType,
} from './component.js';

export { EMPTY_SIGNATURE, Signature } from './signature.js';

export { CHUNK_CAPACITY, Chunk } from './chunk.js';
export type { NumericArray } from './chunk.js';

export { Archetype } from './archetype.js';
export type { EntityLocation } from './archetype.js';

export { ChunkView, Query1, Query2, Query3, QueryBase } from './query.js';

export { CommandBuffer, QueryBuilder, World, withValue } from './world.js';
export type { ComponentSpec, WorldStats } from './world.js';

export { EcsScheduler, ecsContext } from './systems.js';
export type { EcsContext, EcsSystem, SystemTiming } from './systems.js';

export { EcsRuntime } from './runtime.js';
export type { EcsRuntimeOptions } from './runtime.js';

export { EntityQueue, EntityTable } from './registry.js';

export { EventQueue } from './queue.js';

export { SpatialHash } from './spatial.js';
export type { SpatialHit } from './spatial.js';

export { chainDamage, flatKnockback, nearestInSphere, selectChain, selectInCone, selectInSphere } from './damage.js';
export type {
  ChainStep,
  ConeQueryOptions,
  DamageTarget,
  SphereQueryOptions,
  Vec3Like,
} from './damage.js';

export { ResourceStore } from './resources.js';

export { fingerprint } from './fingerprint.js';
export type { FingerprintField, FingerprintObjectField } from './fingerprint.js';

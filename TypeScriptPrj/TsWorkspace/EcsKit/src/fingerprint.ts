/**
 * 世界指纹：把"当前所有实体 + 指定数值列的取值"压成一个 32 位整数。
 *
 * 用途是**确定性校验**，不是存档：同一 seed 跑两次，逐帧指纹必须完全相等；
 * 一次迁移（换存储/换系统顺序）前后也能靠它定位第一帧开始分叉的位置。
 * 因为只做 32 位哈希，碰撞概率对"同规模逐帧比对"足够低（不是密码学摘要）。
 *
 * 参与哈希的东西：
 * - archetype 的签名（组件集合）与出现顺序；
 * - chunk 内的行顺序与实体句柄（含版本，能发现"回收后旧句柄复活"）；
 * - 调用方点名的数值字段（`f32/f64/i32` 列都按原始位模式混入，不做量化）。
 *
 * 不参与：对象组件的字段。对象列里是 THREE.Vector3 / brain 这类引用，
 * 通用层不该知道怎么遍历它们；需要比对的对象状态由调用方自己投影成数值组件，
 * 或者另写一个业务侧的指纹函数——这正是"内核通用、语义在产品"的边界。
 */

import type { NumericComponentType, ObjectComponentType } from './component.js';
import type { World } from './world.js';

export interface FingerprintField {
  readonly type: NumericComponentType;
  readonly field: string;
}

/** 对象组件里参与哈希的数值字段（支持一级路径，如 `pos.x`）。 */
export interface FingerprintObjectField {
  readonly type: ObjectComponentType<object>;
  readonly path: string;
}

const FNV_OFFSET = 0x811c9dc5;
const FNV_PRIME = 0x01000193;

const scratch = new Float64Array(1);
const scratchBits = new Uint32Array(scratch.buffer);

function mix(hash: number, value: number): number {
  return Math.imul(hash ^ (value | 0), FNV_PRIME);
}

function mixString(hash: number, text: string): number {
  for (let i = 0; i < text.length; i++) hash = mix(hash, text.charCodeAt(i));
  return hash;
}

/** 数值按 IEEE-754 位模式混入：1 与 1.0000001 不会被量化成同一个值。 */
function mixNumber(hash: number, value: number): number {
  scratch[0] = value;
  hash = mix(hash, scratchBits[0]);
  return mix(hash, scratchBits[1]);
}

/**
 * 计算世界指纹。`numeric` / `objects` 的顺序参与哈希——两次调用要传同一个顺序。
 * 返回无符号 32 位整数。
 */
export function fingerprint(
  world: World,
  numeric: readonly FingerprintField[] = [],
  objects: readonly FingerprintObjectField[] = [],
): number {
  let hash = FNV_OFFSET;
  const archetypes = world.archetypes();
  hash = mix(hash, archetypes.length);

  for (let a = 0; a < archetypes.length; a++) {
    const archetype = archetypes[a];
    hash = mix(hash, a);
    hash = mixString(hash, archetype.signature.key);
    hash = mix(hash, archetype.count);

    archetype.forEachLiveChunk((chunk) => {
      hash = mix(hash, chunk.count);
      for (let row = 0; row < chunk.count; row++) hash = mix(hash, chunk.entities[row]);
      for (let f = 0; f < numeric.length; f++) {
        const spec = numeric[f];
        if (!chunk.hasColumn(spec.type.id)) continue;
        const column = chunk.numericField(spec.type.id, spec.field);
        for (let row = 0; row < chunk.count; row++) hash = mixNumber(hash, column[row]);
      }
      for (let f = 0; f < objects.length; f++) {
        const spec = objects[f];
        if (!chunk.hasColumn(spec.type.id)) continue;
        const column = chunk.objectColumn<object>(spec.type.id);
        for (let row = 0; row < chunk.count; row++) {
          const value = readPath(column[row], spec.path);
          hash = mixNumber(hash, typeof value === 'number' ? value : Number.NaN);
        }
      }
    });
  }

  return hash >>> 0;
}

/** 读取 `a.b.c` 形态的数值路径；中间缺失返回 NaN（NaN 的位模式稳定，便于比对）。 */
function readPath(target: object, path: string): number {
  let current: unknown = target;
  for (const part of path.split('.')) {
    if (current === null || typeof current !== 'object') return Number.NaN;
    current = (current as Record<string, unknown>)[part];
  }
  return typeof current === 'number' ? current : Number.NaN;
}

/**
 * 3D 坐标/寻址：C# `GameEditor.VirtualMatrix.Grid.Coord3` 与
 * `MathematicalAlgorithms.Spatial.ChunkSpace` 的 TS 对等实现。
 *
 * 纪律：
 * - `>>` 为算术右移（与 C# int 一致，负坐标向下取整）；
 * - chunkSize 必须是 2 的幂，否则抛错；
 * - 块键为 21 位/轴打包的 63 位值，超出 Number 安全整数 ⇒ 用 bigint。
 */

export const DEFAULT_CHUNK_SIZE = 32;

/** 与 C# `ChunkSpace.ChunkKey` 同一协议：21 位/轴，中心偏移 1<<20。 */
export const CHUNK_KEY_OFFSET = 1 << 20;
export const CHUNK_KEY_MASK = 0x1fffffn;

export interface Coord3 {
  readonly x: number;
  readonly y: number;
  readonly z: number;
}

export function coord3(x: number, y: number, z: number): Coord3 {
  return { x, y, z };
}

export function shiftOf(chunkSize: number): number {
  if (chunkSize <= 0 || (chunkSize & (chunkSize - 1)) !== 0) {
    throw new Error(`chunkSize 必须是 2 的幂，实际 ${chunkSize}`);
  }
  return 31 - Math.clz32(chunkSize);
}

function int32MulChecked(a: number, b: number, what: string): number {
  const product = a * b;
  if (product > 0x7fffffff || product < -0x80000000) {
    throw new Error(`${what} 溢出 int32：${a} * ${b}`);
  }
  return product;
}

/** 体素所在分块索引（算术右移）。 */
export function chunkOf(cell: Coord3, chunkSize: number): Coord3 {
  const shift = shiftOf(chunkSize);
  return { x: cell.x >> shift, y: cell.y >> shift, z: cell.z >> shift };
}

/** 分块起始体素坐标。 */
export function chunkOrigin(chunk: Coord3, chunkSize: number): Coord3 {
  shiftOf(chunkSize);
  return {
    x: int32MulChecked(chunk.x, chunkSize, 'chunkOrigin.x'),
    y: int32MulChecked(chunk.y, chunkSize, 'chunkOrigin.y'),
    z: int32MulChecked(chunk.z, chunkSize, 'chunkOrigin.z'),
  };
}

/** 块内扁平局部索引：`x | y<<s | z<<2s`（与 C# 逐位一致）。 */
export function localIndex(cell: Coord3, chunkSize: number): number {
  const shift = shiftOf(chunkSize);
  const mask = chunkSize - 1;
  return (cell.x & mask) | ((cell.y & mask) << shift) | ((cell.z & mask) << (2 * shift));
}

/** 局部索引 → 块内分量。 */
export function localAxes(local: number, chunkSize: number): Coord3 {
  const shift = shiftOf(chunkSize);
  const mask = chunkSize - 1;
  return {
    x: local & mask,
    y: (local >> shift) & mask,
    z: (local >> (2 * shift)) & mask,
  };
}

/** 浮点世界坐标 → 体素索引（Floor，负坐标不向零截断）。 */
export function toVoxel(world: number): number {
  return Math.floor(world);
}

/** 分块三维键（21 位/轴打包，带 1<<20 偏移；负索引可表示）。 */
export function chunkKey(chunk: Coord3): bigint {
  const offset = CHUNK_KEY_OFFSET;
  const mask = CHUNK_KEY_MASK;
  const ax = BigInt((chunk.x + offset) | 0) & mask;
  const ay = BigInt((chunk.y + offset) | 0) & mask;
  const az = BigInt((chunk.z + offset) | 0) & mask;
  return ax | (ay << 21n) | (az << 42n);
}

export function chunkKeyString(chunk: Coord3): string {
  return chunkKey(chunk).toString(10);
}

/** 稳定的字符串键（仅用于 Map/Set，不参与数值对拍）。 */
export function chunkKeyId(chunk: Coord3): string {
  return `${chunk.x},${chunk.y},${chunk.z}`;
}

/** 从块键还原分块索引。 */
export function chunkOfKey(key: bigint): Coord3 {
  const mask = CHUNK_KEY_MASK;
  return {
    x: Number(key & mask) - CHUNK_KEY_OFFSET,
    y: Number((key >> 21n) & mask) - CHUNK_KEY_OFFSET,
    z: Number((key >> 42n) & mask) - CHUNK_KEY_OFFSET,
  };
}

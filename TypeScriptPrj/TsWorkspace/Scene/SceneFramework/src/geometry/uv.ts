/**
 * UV 接缝与岛屿重投影 —— 引擎无关纯计算。
 *
 * 现状 `geometry/atlas.ts` 只做「矩形 → 槽位」的排布，没有接缝规划，也没有把岛 UV 映射进
 * 目标槽位的坐标变换；写端因此拿不到「这块岛该落在图集哪一格」的可复现映射。
 *
 * 本模块补两件纯计算：
 * - `markSeamEdges`：标记只被一个三角引用的边（网格开口/岛边界）——切缝规划的输入。
 * - `projectIslandToSlot`：把一块岛的 UV 先归一化到自身包围盒，再映射进目标槽位，
 *   可选 90° 旋转，输出确定性、可逐位复现的新 UV 列表。
 *
 * 边界：只出坐标映射，不改写任何网格 UV 顶点属性（写端归切片 04），也不创建 THREE 对象。
 * 映射是「拉伸进槽位」而非保比例缩放，拉伸比仍由 `geometry/quality.ts` 门禁在写端校验。
 */

import type { AtlasSlot } from "./atlas.js";

/** 归一化时判定包围盒退化的容差（岛 UV 长宽为 0 时按中心点处理）。 */
const SIZE_EPS = 1e-12;

/** UV 层错误：稳定 code，供上层门禁/诊断归类。 */
export class UvError extends Error {
  readonly code: string;
  readonly detail: unknown;
  constructor(code: string, message: string, detail?: unknown) {
    super(message);
    this.code = code;
    this.detail = detail;
  }
}

/** 边键：两个顶点编号升序拼接（与 `geometry/quality.ts` 的 edgeKey 同格式）。 */
function edgeKey(a: number, b: number): string {
  return a < b ? `${a}|${b}` : `${b}|${a}`;
}

/**
 * 标记接缝边：只被一个三角引用的边即网格开口 / UV 岛边界。
 *
 * 纯拓扑判定，逐三角计数后取 count === 1 的边；同时被两个及以上三角引用的边不是接缝。
 *
 * @param indices   三角索引（每 3 个一组）。
 * @param positions 顶点坐标（xyz 扁平）；给了就跳过两端点重合的零长度退化边
 *                 （这类边既不是开口也没有切缝价值）。不给则纯按拓扑计数。
 * @returns 接缝边键集合（`"较小顶点|较大顶点"`）。集合按首次出现顺序插入，遍历顺序确定。
 */
export function markSeamEdges(
  indices: ArrayLike<number>,
  positions?: ArrayLike<number> | null,
): Set<string> {
  if (indices.length % 3 !== 0) {
    throw new UvError("uv/invalid-indices", "indices 长度必须是 3 的倍数", { length: indices.length });
  }
  if (positions !== undefined && positions !== null && positions.length % 3 !== 0) {
    throw new UvError("uv/invalid-positions", "positions 长度必须是 3 的倍数", { length: positions.length });
  }

  const counts = new Map<string, number>();
  for (let tri = 0; tri < indices.length / 3; tri++) {
    const a = indices[tri * 3] as number;
    const b = indices[tri * 3 + 1] as number;
    const c = indices[tri * 3 + 2] as number;
    for (const [x, y] of [[a, b], [b, c], [c, a]] as const) {
      const key = edgeKey(x, y);
      counts.set(key, (counts.get(key) ?? 0) + 1);
    }
  }

  const seams = new Set<string>();
  for (const [key, count] of counts) {
    if (count !== 1) continue;
    if (positions) {
      const [rawA, rawB] = key.split("|");
      const a = Number(rawA);
      const b = Number(rawB);
      const same =
        Math.abs((positions[a * 3] as number) - (positions[b * 3] as number)) <= SIZE_EPS &&
        Math.abs((positions[a * 3 + 1] as number) - (positions[b * 3 + 1] as number)) <= SIZE_EPS &&
        Math.abs((positions[a * 3 + 2] as number) - (positions[b * 3 + 2] as number)) <= SIZE_EPS;
      if (same) continue;
    }
    seams.add(key);
  }
  return seams;
}

/**
 * 把一块岛的 UV 映射进目标槽位。
 *
 * 步骤：先把岛 UV 各自按 u/v 包围盒归一化到 [0,1]²，再按槽位 `[u0,v0,u1,v1]` 拉伸填充；
 * `rotate = true` 时先做 90° 逆时针转置 `(nu,nv) → (1-nv, nu)`，供旋转装箱的窄槽使用。
 *
 * 退化岛（包围盒某边长为 0）按该方向中心 0.5 处理，不产生除零；输出顺序与输入一致。
 *
 * @param islandUv 岛内逐顶点 UV（`[u,v]` 对）。
 * @param slot     目标槽位（归一化 UV 矩形）。
 * @param rotate   是否 90° 旋转；默认 false。
 */
export function projectIslandToSlot(
  islandUv: readonly (readonly [number, number])[],
  slot: AtlasSlot,
  rotate = false,
): [number, number][] {
  const { u0, v0, u1, v1 } = slot;
  if (
    !Number.isFinite(u0) ||
    !Number.isFinite(v0) ||
    !Number.isFinite(u1) ||
    !Number.isFinite(v1) ||
    !(u1 > u0) ||
    !(v1 > v0)
  ) {
    throw new UvError("uv/invalid-slot", `槽位 ${slot.id} 必须满足 u0<u1、v0<v1 且有限`, { slot });
  }

  if (islandUv.length === 0) return [];

  let minU = Number.POSITIVE_INFINITY;
  let minV = Number.POSITIVE_INFINITY;
  let maxU = Number.NEGATIVE_INFINITY;
  let maxV = Number.NEGATIVE_INFINITY;
  for (const [u, v] of islandUv) {
    if (!Number.isFinite(u) || !Number.isFinite(v)) {
      throw new UvError("uv/invalid-uv", "岛 UV 必须是有限数", { u, v });
    }
    if (u < minU) minU = u;
    if (u > maxU) maxU = u;
    if (v < minV) minV = v;
    if (v > maxV) maxV = v;
  }

  const sizeU = maxU - minU;
  const sizeV = maxV - minV;
  const width = u1 - u0;
  const height = v1 - v0;

  return islandUv.map(([u, v]) => {
    const nu = sizeU > SIZE_EPS ? (u - minU) / sizeU : 0.5;
    const nv = sizeV > SIZE_EPS ? (v - minV) / sizeV : 0.5;
    const [x, y] = rotate ? [1 - nv, nu] : [nu, nv];
    return [u0 + x * width, v0 + y * height] as [number, number];
  });
}

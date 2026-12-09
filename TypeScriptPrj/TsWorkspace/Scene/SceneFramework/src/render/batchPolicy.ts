/**
 * 静态合批的分组策略：与 THREE / WebGL 无关的纯数学。
 *
 * 职责边界：
 * - 这里只决定「哪些件能进同一批」「每一批落在哪一格」，输出候选 id 的分组；
 * - 真正创建 InstancedMesh、摘掉原节点的执行层在 `scene-framework-three`。
 *
 * 为什么分组键要带这些字段（决定"无损"成立的前提）：
 * - `geometry | material`：同一份顶点数据 + 同一份纹理/参数，实例矩阵只替换 model matrix，
 *   光栅化、shader 分支、纹理采样全部不变；
 * - `castShadow / receiveShadow`：三遍渲染里投不投影、接不接收阴影是逐对象开关，
 *   混进同一批会让其中一半的行为被另一半覆盖；
 * - `renderOrder`：three 的排序键之一，合并会改写绘制顺序；保留它才能让"同序"的一起合并；
 * - `layer`：主相机与武器相机按 layer 过滤，跨 layer 合批等于把武器并进世界。
 *
 * 分块（chunk）：合并把 N 个 Mesh 压成 1 次提交，代价是这一个批次的包围盒覆盖整块区域；
 * 不分块会让视锥剔除失效（整场只有几十个巨大 AABB，永远都在视锥里）。按空间分块后，
 * 每一块各自可剔，调用数取决于"视锥内命中几块"，而不是"一共有几批"。
 */

import type { Vec3 } from "../math/vec3.js";

/** 一个可参与合批的网格的身份与空间位置。 */
export interface BatchCandidate {
  /** 稳定标识（由调用方给，执行层用它找回原对象）。 */
  readonly id: string;
  readonly geometry: string;
  readonly material: string;
  /** 世界坐标中心，用来算分块格；不分块时可给 0。 */
  readonly position: Vec3;
  readonly castShadow: boolean;
  readonly receiveShadow: boolean;
  readonly renderOrder: number;
  readonly layer: number;
}

export interface MeshBatchOptions {
  /** 空间分块边长（米）；0 表示不分块。 */
  readonly chunkSize?: number;
  /** 少于该数量的组不建批：拆成 1 次实例化和 1 次原样提交的收益一样，反而多一次状态切换。 */
  readonly minCount?: number;
}

export interface MeshBatchGroup {
  readonly key: string;
  /** 分块坐标；不分块时为 `0,0`。 */
  readonly cellX: number;
  readonly cellZ: number;
  readonly geometry: string;
  readonly material: string;
  readonly castShadow: boolean;
  readonly receiveShadow: boolean;
  readonly renderOrder: number;
  readonly layer: number;
  readonly ids: readonly string[];
}

export interface MeshBatchPlan {
  readonly groups: readonly MeshBatchGroup[];
  readonly candidates: number;
  readonly batched: number;
  /** 因组内数量不足 `minCount` 而原样保留的候选数。 */
  readonly singles: number;
}

const DEFAULT_MIN_COUNT = 2;

function cellIndex(value: number, size: number): number {
  if (!(size > 0) || !Number.isFinite(value)) return 0;
  return Math.floor(value / size);
}

/** 分组键：所有会影响最终像素与绘制行为的维度都必须在键里。 */
export function batchKeyOf(candidate: BatchCandidate, chunkSize = 0): string {
  const cellX = cellIndex(candidate.position.x, chunkSize);
  const cellZ = cellIndex(candidate.position.z, chunkSize);
  return [
    candidate.geometry,
    candidate.material,
    candidate.castShadow ? "s1" : "s0",
    candidate.receiveShadow ? "r1" : "r0",
    `o${candidate.renderOrder}`,
    `l${candidate.layer}`,
    `c${cellX},${cellZ}`,
  ].join("|");
}

/**
 * 把候选件分组成批次计划。
 *
 * 纯函数：同样的输入永远得到同样的分组与同样的顺序（按候选出现顺序累积），
 * 执行层据此按原遍历顺序写实例矩阵，透明与叠层物体的相对次序不被合并打乱。
 */
export function planMeshBatches(
  candidates: readonly BatchCandidate[],
  options: MeshBatchOptions = {},
): MeshBatchPlan {
  const chunkSize = Math.max(0, options.chunkSize ?? 0);
  const minCount = Math.max(1, options.minCount ?? DEFAULT_MIN_COUNT);

  const order: string[] = [];
  const buckets = new Map<string, BatchCandidate[]>();

  for (const candidate of candidates) {
    const key = batchKeyOf(candidate, chunkSize);
    let bucket = buckets.get(key);
    if (!bucket) {
      bucket = [];
      buckets.set(key, bucket);
      order.push(key);
    }
    bucket.push(candidate);
  }

  const groups: MeshBatchGroup[] = [];
  let batched = 0;
  let singles = 0;

  for (const key of order) {
    const bucket = buckets.get(key)!;
    if (bucket.length < minCount) {
      singles += bucket.length;
      continue;
    }
    const first = bucket[0];
    groups.push({
      key,
      cellX: cellIndex(first.position.x, chunkSize),
      cellZ: cellIndex(first.position.z, chunkSize),
      geometry: first.geometry,
      material: first.material,
      castShadow: first.castShadow,
      receiveShadow: first.receiveShadow,
      renderOrder: first.renderOrder,
      layer: first.layer,
      ids: bucket.map((candidate) => candidate.id),
    });
    batched += bucket.length;
  }

  return { groups, candidates: candidates.length, batched, singles };
}

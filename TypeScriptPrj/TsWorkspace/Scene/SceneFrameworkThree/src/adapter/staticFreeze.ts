import type * as THREE from 'three';

/**
 * 静态批次冻结原语（引擎借鉴 04 · 切片 1）。
 *
 * three 的 `InstancedMesh` 即使在静态场景里也默认每帧 `updateMatrixWorld()` 递归重算；
 * 合批产出挂树后不会再动，冻结把这份每帧 CPU 开销去掉，同时给增量改桶提供明确的
 * 「先解冻 → 改矩阵/实例 → 再冻结」契约：
 * - `freezeStatic(obj)`：先补算一次世界矩阵，再关闭 `matrixAutoUpdate` / `matrixWorldAutoUpdate`；
 * - `thawStatic(obj)`：还原标志并补算一次，历史冻结期间父节点移动的偏差在这里追平；
 * - 幂等，可嵌套调用；状态记在 WeakMap + userData（诊断/序列化友好）。
 *
 * 注意：冻结只关矩阵计算，不关 `visible` / `count` / `layers`，ChunkCuller、Ablator 仍可正常切。
 */
export const STATIC_FROZEN_KEY = 'staticFrozen';

interface FrozenFlags {
  readonly matrixAutoUpdate: boolean;
  readonly matrixWorldAutoUpdate: boolean;
  readonly matrixWorldNeedsUpdate: boolean;
}

const frozenFlags = new WeakMap<THREE.Object3D, FrozenFlags>();

/** 节点是否处于冻结态。 */
export function isStaticFrozen(object: THREE.Object3D): boolean {
  return frozenFlags.has(object);
}

/**
 * 冻结节点矩阵：世界矩阵只算这一次。
 * 已冻结时直接返回（幂等）。调用方应保证节点已挂在最终父节点下。
 */
export function freezeStatic(object: THREE.Object3D): void {
  if (frozenFlags.has(object)) return;
  frozenFlags.set(object, {
    matrixAutoUpdate: object.matrixAutoUpdate,
    matrixWorldAutoUpdate: object.matrixWorldAutoUpdate,
    matrixWorldNeedsUpdate: object.matrixWorldNeedsUpdate,
  });
  // 用当前变换补一次 matrix 与 matrixWorld；之后渲染只读这份结果。
  object.updateMatrixWorld(true);
  object.matrixAutoUpdate = false;
  object.matrixWorldAutoUpdate = false;
  object.matrixWorldNeedsUpdate = false;
  const data = object.userData as Record<string, unknown>;
  data[STATIC_FROZEN_KEY] = true;
}

/** 解冻节点：恢复原始矩阵更新标志并立刻补算一次。未冻结时无操作。 */
export function thawStatic(object: THREE.Object3D): void {
  const saved = frozenFlags.get(object);
  if (!saved) return;
  frozenFlags.delete(object);
  object.matrixAutoUpdate = saved.matrixAutoUpdate;
  object.matrixWorldAutoUpdate = saved.matrixWorldAutoUpdate;
  object.matrixWorldNeedsUpdate = saved.matrixWorldNeedsUpdate;
  const data = object.userData as Record<string, unknown>;
  delete data[STATIC_FROZEN_KEY];
  object.updateMatrixWorld(true);
}

/**
 * 冻结一棵静态子树里的所有节点（可选过滤）。
 * 只用于「整棵都不会再动」的静态输出；动态组、挂点、交互体由 filter 排除。
 */
export function freezeStaticTree(
  root: THREE.Object3D,
  filter?: (object: THREE.Object3D) => boolean,
): number {
  let count = 0;
  root.traverse((object) => {
    if (filter && !filter(object)) return;
    freezeStatic(object);
    count += 1;
  });
  return count;
}

/** 解冻一棵子树里的所有已冻结节点。 */
export function thawStaticTree(root: THREE.Object3D): number {
  let count = 0;
  root.traverse((object) => {
    if (!isStaticFrozen(object)) return;
    thawStatic(object);
    count += 1;
  });
  return count;
}
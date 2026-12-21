/**
 * 静态资产实例压实：把已经建好的场景图里「同几何 + 同材质」的部件合成 InstancedMesh。
 *
 * 为什么放在建图之后而不是建图之中：
 * - `AssetLibrary.instantiate()` 的语义是「每个 part 一个 Mesh」，一件模型几十个绘制调用；
 *   同一份几何还会被阴影与反射各画一遍。建图期不知道哪些实例会重复，压实只能在建完之后做；
 * - 与 `BatchCollector` 分开：那是构建期的声明式合批（调用方从一开始就说"这些进同一条实例流"），
 *   本函数是事后的图压缩，不改任何构建代码，也不改实例化语义。
 *
 * 判等用 `geometry.uuid | material.uuid`：资产库给同资产同部件共享几何与材质，
 * uuid 相同即同一份资源。合并后只摘「确实进了批次」的 Mesh——合不进批的（蒙皮、多材质、
 * 隐藏、无几何、本身已是 InstancedMesh）必须留在原地，否则会连同实例组一起消失，
 * 这正是"有这件道具却看不见"的第一现场；`skipped` 就是这类对象的计数。
 */

import * as THREE from "three";
import { tintFreeSignature } from "./materialCanon.js";
import { renderPolicyOf } from "./materialBuilder.js";
import { freezeStatic } from "./staticFreeze.js";

/**
 * 资产实例在 `userData` 上的标记键：值为资产 id。
 *
 * 约定：谁把资产放进场景，谁负责打这个标记（`placeAsset` 的包装层或产品自己的落位函数）。
 * 压实只认标记，不猜结构——没有标记的组一律不动。
 */
export const ASSET_INSTANCE_KEY = "glbId";

export interface CompactStats {
  /** 参与合并的资产实例组数。 */
  instances: number;
  /** 合并前的 Mesh 数。 */
  parts: number;
  /** 合并后新增的 InstancedMesh 数（≈ 该图的静态件绘制调用数）。 */
  draws: number;
  /** 进了实例组但没能合进批次的 Mesh 数。不为 0 即"有物体消失在实例组里"的证据。 */
  skipped: number;
  /** 分块边长（米）；0 表示不分块（整张图的同类部件共用一批）。 */
  chunkSize: number;
}

export interface CompactOptions {
  /** 实例标记键；缺省 `ASSET_INSTANCE_KEY`。 */
  readonly markerKey?: string;
  /**
   * 空间分块边长（米）；0/缺省 = 不分块。
   *
   * 不分块时，一个"部件类型"的 InstancedMesh 的包围盒覆盖整张图，于是**永远在视锥里**：
   * 40 个分布在全图的实例组只看得见 5 个，剩下 35 个的顶点照样提交。分块后按格各建一批，
   * 视锥剔除才有东西可剔——代价是批次数变多（同一部件类型在几格里出现就建几批）。
   */
  readonly chunkSize?: number;
  /**
   * 把「只有色调不同」的材质并进同一批，色值改走 `instanceColor`。
   *
   * 判据是 `tintFreeSignature`（除 `color` 外逐字段相等），因此着色输入完全一致、像素不变：
   * 母材质把 color 置白，各实例的颜色乘在 diffuse 的同一处（`diffuse = map * color * instanceColor`）。
   * 默认关闭，保持"材质实例必须同一个"的老语义。
   */
  readonly splitTint?: boolean;
}

interface Bucket {
  geometry: THREE.BufferGeometry;
  material: THREE.Material;
  matrices: THREE.Matrix4[];
  /** `splitTint` 打开时逐实例记的色调（母材质须置白）。 */
  colors?: THREE.Color[];
  /** 空间分块标签（`c<格X>,<格Z>`）；不分块时为空串。写入 `userData.chunkKey` 供可见性差分用。 */
  cell: string;
}

/**
 * 给批次打「落点中心 + 半径」，供远景裁撤判距。
 *
 * 半径取 `InstancedMesh.boundingSphere`（three 用它做视锥剔除，已经把所有实例矩阵算进去），
 * 而不是 `geometry.boundingSphere`——本工程的几何是 KHR_mesh_quantization 的 int16，
 * 节点矩阵里带着反量化缩放，几何包围球是"量化单位"里的 3 万级数值，直接拿来当米用会
 * 把所有批次都判成跨全图（实测 2,495 批全部豁免，裁撤等于没开）。
 */
export function tagChunkExtent(instanced: THREE.InstancedMesh, chunkKey: string): void {
  instanced.userData.chunkKey = chunkKey;
  const sphere = instanced.boundingSphere;
  if (!sphere) {
    instanced.userData.chunkCenter = { x: 0, y: 0, z: 0 };
    instanced.userData.chunkRadius = Number.POSITIVE_INFINITY;
    return;
  }
  instanced.userData.chunkCenter = { x: sphere.center.x, y: sphere.center.y, z: sphere.center.z };
  instanced.userData.chunkRadius = sphere.radius;
}

/**
 * 祖先链上是否有动态/禁合批标记。
 *
 * 与 `isStaticEligible` 同一套语义（`dynamic` / `noBatch` 谁打上谁生效）：
 * 压实会摘掉 Mesh 并把它折进 InstancedMesh，一旦被压，单独 `visible = false`
 * 就再也藏不掉这一件（藏的是整批）。可采集/可破坏的件必须靠这条线留住自己的身份。
 */
function markedDynamic(object: THREE.Object3D): boolean {
  let node: THREE.Object3D | null = object;
  while (node) {
    if (node.userData?.dynamic === true || node.userData?.noBatch === true) return true;
    node = node.parent;
  }
  return false;
}

/**
 * 把静态资产实例按「几何 + 材质」合并成 InstancedMesh，返回压实账目。
 *
 * 只处理 `isMesh` 且非 SkinnedMesh、非 InstancedMesh、材质非数组、可见的对象；
 * 其余原样留在场景里，并计入 `skipped`。
 */
export function compactAssetInstances(
  root: THREE.Object3D,
  options: CompactOptions = {},
): CompactStats {
  const markerKey = options.markerKey ?? ASSET_INSTANCE_KEY;
  const chunkSize = Math.max(0, options.chunkSize ?? 0);
  const splitTint = options.splitTint === true;
  const empty: CompactStats = { instances: 0, parts: 0, draws: 0, skipped: 0, chunkSize };
  root.updateMatrixWorld(true);

  const targets: THREE.Object3D[] = [];
  root.traverse((object) => {
    if (object === root) return;
    const id = object.userData?.[markerKey];
    if (typeof id === "string" && object.visible !== false && !markedDynamic(object)) targets.push(object);
  });
  if (targets.length === 0) return empty;

  const rootInverse = root.matrixWorld.clone().invert();
  const buckets = new Map<string, Bucket>();
  const merged: THREE.Mesh[] = [];
  const instanceWorld = new THREE.Matrix4();
  const partWorld = new THREE.Matrix4();
  let parts = 0;
  let skipped = 0;

  for (const instance of targets) {
    instanceWorld.multiplyMatrices(rootInverse, instance.matrixWorld);
    instance.traverse((child) => {
      if (child === instance) return;
      const mesh = child as THREE.Mesh;
      if (!mesh.isMesh) return;
      // InstancedMesh 本身就是多实例节点，当成单个部件合并会把它的实例矩阵压扁成一份。
      if ((mesh as THREE.InstancedMesh).isInstancedMesh) {
        skipped++;
        return;
      }
      if ((mesh as THREE.SkinnedMesh).isSkinnedMesh) {
        skipped++;
        return;
      }
      if (!mesh.geometry || !mesh.material || Array.isArray(mesh.material)) {
        skipped++;
        return;
      }
      if (mesh.visible === false) {
        skipped++;
        return;
      }

      const material = mesh.material as THREE.Material;
      // 能力位：不可合批策略（translucent 等）不压实，留在原地逐件提交。
      if (!renderPolicyOf(material).batchable) {
        skipped++;
        return;
      }
      partWorld.multiplyMatrices(instanceWorld, mesh.matrix);
      // 分组格按"部件在世界里的落点"算：同一部件类型散落在不同区域时要各建一批，否则
      // 这一批的包围盒还是覆盖整张图，分块就白分了。
      // splitTint 打开时键里用「去掉色调的签名」：只有 color 不同的材质落进同一桶。
      const materialKey = splitTint ? tintFreeSignature(material) : material.uuid;
      let key = `${mesh.geometry.uuid}|${materialKey}`;
      let cell = "";
      if (chunkSize > 0) {
        const cellX = Math.floor(partWorld.elements[12] / chunkSize);
        const cellZ = Math.floor(partWorld.elements[14] / chunkSize);
        cell = `c${cellX},${cellZ}`;
        key += `|${cell}`;
      }
      let bucket = buckets.get(key);
      if (!bucket) {
        bucket = { geometry: mesh.geometry, material, matrices: [], colors: splitTint ? [] : undefined, cell };
        buckets.set(key, bucket);
      }
      if (splitTint) {
        const tint = (material as { color?: THREE.Color }).color;
        bucket.colors!.push(tint ? tint.clone() : new THREE.Color(1, 1, 1));
      }
      bucket.matrices.push(partWorld.clone());
      merged.push(mesh);
      parts++;
    });
  }

  let draws = 0;
  for (const bucket of buckets.values()) {
    if (bucket.matrices.length === 0) continue;
    const count = bucket.matrices.length;
    // 一桶里出现多种色调时，母材质复制一份并置白，色值改由 instanceColor 承载。
    // 只有一种色调就不必复制：直接用原件，实例颜色保持默认白，结果与原来逐位一致。
    let material = bucket.material;
    let colors: THREE.Color[] | undefined;
    if (splitTint && bucket.colors && count > 1) {
      const first = bucket.colors[0];
      const varied = bucket.colors.some((c) => !c.equals(first));
      if (varied) {
        material = bucket.material.clone();
        const tint = (material as { color?: THREE.Color }).color;
        tint?.setRGB(1, 1, 1);
        colors = bucket.colors;
      }
    }
    const instanced = new THREE.InstancedMesh(bucket.geometry, material, count);
    instanced.name = `batch:${bucket.material.name || bucket.material.type}`;
    const policy = renderPolicyOf(material);
    instanced.castShadow = policy.castShadow;
    instanced.receiveShadow = policy.receiveShadow;
    instanced.renderOrder = policy.renderOrder;
    instanced.instanceMatrix.setUsage(THREE.StaticDrawUsage);
    for (let i = 0; i < count; i++) instanced.setMatrixAt(i, bucket.matrices[i]);
    instanced.instanceMatrix.needsUpdate = true;
    if (colors) {
      for (let i = 0; i < count; i++) instanced.setColorAt(i, colors[i]);
      if (instanced.instanceColor) instanced.instanceColor.needsUpdate = true;
    }
    instanced.computeBoundingSphere();
    // 记下这一批的落点范围：远景裁撤（`ChunkCuller`）靠它判断"这一批离相机多远"，
    // 不必每帧重算 19k 个实例矩阵。
    // `chunkKey` 是批次在目标集差分里的稳定身份：材质（或克隆前的母材质）名 + 分块格（不分块时带序号），
    // 跨帧不变，才能把 removedChunks / activatedLods 对回具体哪一批。
    const label = bucket.material.name || bucket.material.type;
    tagChunkExtent(instanced, `batch:${label}:${bucket.cell || `#${draws}`}`);
    root.add(instanced);
    // 静态实例桶挂树即冻结：世界矩阵只算这一次，增量改桶前必须 thawStatic。
    freezeStatic(instanced);
    draws++;
  }

  // 只摘"确实进了批次"的 Mesh：合不进批的必须留在原地，否则会连同实例组一起消失。
  for (const mesh of merged) mesh.removeFromParent();
  // 合并后空掉的实例组顺手摘掉；还挂着东西的组、以及本身就是可渲染节点的组（被判为实例的
  // InstancedMesh）一律保留。
  for (const instance of targets) {
    if ((instance as THREE.Mesh).isMesh) continue;
    if (instance.children.length === 0) instance.removeFromParent();
  }

  return { instances: targets.length, parts, draws, skipped, chunkSize };
}

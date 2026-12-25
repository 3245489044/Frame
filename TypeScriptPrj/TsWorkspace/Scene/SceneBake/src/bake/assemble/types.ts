/** 烘焙中间结构：GLB 写入器与预览/校验共用的「单文件产品」内存形态。 */

import type { BakeMaterial } from "../../recipe/materials.js";

export type Vec3 = readonly [number, number, number];

/** 单材质槽：一组三角形索引 + 该槽材质；多槽网格在写端拆成多个 primitive。 */
export interface MeshSlot {
  readonly materialId: string;
  readonly triangles: Uint32Array;
}

/** 相对 morph target（Blender shape key / glTF morph target）：每顶点位移，与 positions 同空间（资产空间、米）。 */
export interface BakedMorphTarget {
  readonly name: string;
  readonly deltas: Float32Array;
}

export interface BakedMesh {
  /** 内容哈希（几何 + 材质），用于跨实例去重。 */
  readonly key: string;
  readonly materialId: string;
  readonly positions: Float32Array;
  readonly normals: Float32Array;
  readonly uvs: Float32Array | null;
  /** 每顶点线性 albedo（GLB COLOR_0，乘到 baseColor 上）；没有=纯材质色。 */
  readonly colors?: Float32Array | null;
  /** 纹向轴（GLB TEXCOORD_1 = (axisCode, sign)）；没有=非 grain 材质，不写。 */
  readonly grain?: Float32Array | null;
  /** 几何遮罩（GLB `_GMASK` VEC4：x=凸曲率 y=边缘 z=凹槽 w=预留）；没有=未声明 mask，不写。 */
  readonly mask?: Float32Array | null;
  /** 外观随机（GLB `_SVAR` VEC4：x=phaseU y=phaseV z=variant+flip*0.5 w=tone）；没有=未声明 variation，不写。 */
  readonly svar?: Float32Array | null;
  /** 每顶点切线 [tx,ty,tz,tw]；无 UV 或几何退化时由纯计算层给兜底方向。 */
  readonly tangents: Float32Array | null;
  readonly indices: Uint32Array;
  /** 可选多材质槽；存在时写端按槽拆 primitive，`indices` 仍保留整组索引供统计/回退。 */
  readonly slots?: readonly MeshSlot[];
  /** 蒙皮：每顶点 4 个关节索引（0..255）与 4 个归一化权重；缺省 = 非蒙皮网格。 */
  readonly skinJoints?: Uint8Array;
  readonly skinWeights?: Float32Array;
  /** 相对 morph targets（脸部表情等）；缺省 = 无表情目标。 */
  readonly morphTargets?: readonly BakedMorphTarget[];
}

/** 烘焙后已落到资产空间的关节（绑定姿态）。 */
export interface BakedRigJoint {
  readonly name: string;
  readonly parent: string | null;
  readonly position: Vec3;
}

/** 写端消费的绑定表：关节位置已是资产空间（归一化之后）。 */
export interface BakedRig {
  readonly joints: readonly BakedRigJoint[];
}

export interface BakedNode {
  readonly key: string;
  readonly id: string;
  readonly kind: string;
  readonly loc: string;
  readonly placementId: string;
  readonly tags: readonly string[];
  /** 列主序 4x4（与 THREE / glTF 一致）。 */
  readonly matrix: readonly number[];
  readonly meshIndex: number;
  /** 一个对象被拆成多材质桶时，该节点对应的桶名（首桶省略）。 */
  readonly part?: string;
}

export interface BakedAnchor {
  readonly key: string;
  readonly id: string;
  readonly kind: string;
  readonly loc: string;
  readonly placementId: string;
  readonly tags: readonly string[];
  readonly matrix: readonly number[];
}

export interface BakedCollider {
  readonly nodeId: string;
  readonly placementId: string;
  readonly min: Vec3;
  readonly max: Vec3;
}

/** 资产在世界空间的包围盒；prop scope 恒被归一化到 XZ 居中、min.y=0。 */
export interface BakedFootprint {
  readonly min: Vec3;
  readonly max: Vec3;
  readonly size: Vec3;
  readonly center: Vec3;
}

export interface BakedProvenance {
  readonly name: string;
  readonly sceneId: string;
  readonly version: number;
  readonly recipeHash: string;
  readonly planHash: string;
  readonly pipelineHash: string;
  readonly materialHash: string;
  readonly seed: number;
  readonly profile: string;
  readonly scope: string;
}

export interface BakedStats {
  /** 实际绘制三角数（Σ 每个对象 × 其网格三角数）：实例化后这才是真实开销。 */
  readonly triangleCount: number;
  /** 去重后的唯一网格三角数（决定文件大小，≠ 绘制量）。 */
  readonly uniqueTriangleCount: number;
  readonly vertexCount: number;
  readonly meshCount: number;
  readonly nodeCount: number;
  readonly anchorCount: number;
  readonly colliderCount: number;
  readonly materialCount: number;
  readonly textureCount: number;
  readonly textureSizeMax: number;
  /** 写进 GLB 的 skin 数与关节数；非绑定资产省略。 */
  readonly skinCount?: number;
  readonly jointCount?: number;
}

export interface BakedAsset {
  readonly provenance: BakedProvenance;
  readonly meshes: readonly BakedMesh[];
  readonly nodes: readonly BakedNode[];
  readonly anchors: readonly BakedAnchor[];
  readonly colliders: readonly BakedCollider[];
  readonly materials: readonly BakeMaterial[];
  /** 资产级包围盒；prop scope 归一化后必有，compose/场景可为空。 */
  readonly footprint?: BakedFootprint;
  /** 装配期对全部世界坐标施加的归一化平移（rig 关节表要加同一偏移）。 */
  readonly normalizationOffset?: Vec3;
  /** 绑定表；缺省 = 非蒙皮资产，写端不写 skins。 */
  readonly rig?: BakedRig;
  readonly stats: BakedStats;
}

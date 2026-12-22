/**
 * 实体内核（solid kernel）· 数据契约。
 *
 * 由体量盒 + 洞口表直接生成「带厚度、带洞、转角合并」的水密实体网格：
 * 纯函数、零 THREE、零 DOM，全部为可 JSON 往返的纯数据。
 * 输出可直接进 FinishPass（倒角 / 加权法线 / UV / _RT_GEOM / 材质槽）。
 */

/** 三维点 / 向量：[x, y, z]（米）。 */
export type Vec3 = readonly [number, number, number];

/**
 * 实体网格（单一材质槽 · 焊接顶点索引）。
 *
 * - `positions`：xyz 展平；顶点按位置量化（1e-5 m）焊接，拓扑以顶点编号为身份；
 * - `indices`：三角面顶点编号，逆时针 = 外法线朝外；
 * - `uvs`：**每三角角点** uv2（长度 = indices.length × 2），米制平面投影（1 uv = 1 m），
 *   因此同一顶点在不同朝向面上可有不同 uv，不破坏顶点焊接；
 * - `sharpTags`：每顶点 0/1，1 = 该顶点至少落在一条硬边（相邻面夹角 ≥ hardEdgeAngleDeg）上；
 * - `materialSlot`：材质槽名（FinishPass 按槽合并 / 分桶）。
 */
export interface SolidMesh {
  readonly positions: readonly number[];
  readonly indices: readonly number[];
  readonly uvs: readonly number[];
  readonly sharpTags: readonly number[];
  readonly materialSlot: string;
}

/** 轴对齐包围盒（米）。 */
export interface SolidBounds {
  readonly min: Vec3;
  readonly max: Vec3;
  readonly size: Vec3;
}

/** 网格拓扑 / 几何度量读数（全部可机检）。 */
export interface SolidMetrics {
  readonly vertexCount: number;
  readonly triangleCount: number;
  /** 退化三角数（面积 < degenerateAreaM2）。 */
  readonly degenerateTriangles: number;
  /** 边界边数（只被 1 个三角使用，> 0 即不水密）。 */
  readonly boundaryEdges: number;
  /** 非流形边数（被 > 2 个三角使用）。 */
  readonly nonManifoldEdges: number;
  /** 翻折边数（共边的两个三角沿同向遍历该边 = 朝向不一致）。 */
  readonly foldedEdges: number;
  /** 有符号体积（m³）；外法线朝外时为正。 */
  readonly volume: number;
  /** 表面积（m²）。 */
  readonly area: number;
  readonly bounds: SolidBounds;
  /** 水密闭合（无边界边、无非流形边、无翻折边、无退化三角）。 */
  readonly watertight: boolean;
}

export type SolidIssueCode =
  | "empty-solid"
  | "degenerate-triangle"
  | "boundary-edge"
  | "non-manifold-edge"
  | "folded-edge"
  | "inverted-volume"
  | "invalid-input";

export interface SolidIssue {
  readonly severity: "error" | "warning";
  readonly code: SolidIssueCode;
  readonly message: string;
}

export interface SolidValidation {
  readonly ok: boolean;
  readonly issues: readonly SolidIssue[];
  readonly metrics: SolidMetrics;
}

/** 构建期选项（原语共用）。 */
export interface SolidBuildOptions {
  /** 硬边夹角阈值（度），默认 30；相邻面夹角 ≥ 阈值判硬边并打 sharpTags。 */
  readonly hardEdgeAngleDeg?: number;
  /** 材质槽名，默认 "default"。 */
  readonly materialSlot?: string;
}

/** 2D 点：[x, y] 或 [x, z]（米）。 */
export type SolidVec2 = readonly [number, number];
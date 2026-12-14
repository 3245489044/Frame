/**
 * 参数域网格内核：类型契约（拓扑在平的 (u,v) 域里，形状交给映射函数）。
 *
 * 坐标口径：节点局部坐标（米）。
 */

import type * as THREE from "three";

export type ParamPoint = readonly [number, number, number];

export interface ParamMapSample {
  readonly point: ParamPoint;
  /** 外法线（单位向量）。碗壁的凹陷方向取它的反向。 */
  readonly normal: ParamPoint;
}

/** 映射函数：参数域 `(u,v) ∈ [0,1]²` → 三维点 + 外法线。 */
export type ParamMap = (u: number, v: number) => ParamMapSample;

/** 参数域里的一个孔（眼裂、口裂、鼻孔）。 */
export interface ParamHoleSpec {
  readonly id: string;
  readonly uRange: readonly [number, number];
  /** 镜像孔可省略：由 `mirrorOf` 指向的源孔求出来。 */
  readonly vRange?: readonly [number, number];
  /**
   * 环向镜像：`vRange` 取源孔关于 v=0.5 的镜像，即 `[0.5−v1, 0.5−v0]`。
   *
   * 这条是为了消掉「每个手写镜像都要自己推一遍公式」这个长期 bug 位：
   * 环向角 φ 从 +x 起算、v=φ/360，所以 `x→−x` 的镜像是 **v → 0.5−v**，不是 `1−v`。
   * 参数域里的镜像由烘焙器统一做，配方里只写「eyeL 是 eyeR 的镜像」。
   * 其余字段（shape/innerScale/taper/rings/depth/uRange）照常从本孔读，可与源孔不同。
   */
  readonly mirrorOf?: string;
  /** 内孔形状：椭圆，或带眼角尖的杏仁。 */
  readonly shape?: "ellipse" | "almond";
  /** 内孔相对外框椭圆的缩放 `[横向, 纵向]`。默认 `[0.78, 0.55]`。 */
  readonly innerScale?: readonly [number, number];
  /** 杏仁的收尖强度：`y *= 1 - taper·|cos φ|^1.6`。默认 0.42。 */
  readonly taper?: number;
  /** 碗壁环数，默认 5。 */
  readonly rings?: number;
  /** 深度（米，沿法线**反向**）。默认 0.0045。 */
  readonly depth?: number | readonly [number, number];
}

export interface ParamGridSpec {
  readonly map: ParamMap;
  /** 默认 u 向格子数（会被孔边界插入改变）。 */
  readonly nu?: number;
  /** 默认 v 向格子数。 */
  readonly nv?: number;
  /** 自定义 u 线（归一化 0..1）；给定时忽略 `nu`。 */
  readonly uLines?: readonly number[];
  /** 自定义 v 线（归一化 0..1）；给定时忽略 `nv`。 */
  readonly vLines?: readonly number[];
  readonly holes?: readonly ParamHoleSpec[];
  /** 背面外推厚度（米）；0 表示单层皮。 */
  readonly thickness?: number;
}

export interface ParamGridStats {
  readonly vertexCount: number;
  readonly triangleCount: number;
  readonly quadCount: number;
  readonly cellCount: number;
  readonly holeCount: number;
  readonly holeBoundaryEdges: number;
  readonly openBoundaryEdges: number;
  readonly nonManifoldEdges: number;
  readonly minDepth: number;
}

export interface ParamGridResult {
  readonly geometry: THREE.BufferGeometry;
  readonly stats: ParamGridStats;
}

/** 截面站：`center` + 半轴 `radii`，`power` 是超椭圆指数（2 = 椭圆）。 */
export interface ProfileStation {
  readonly t: number;
  readonly center: readonly [number, number, number];
  /** `[横向半轴, 纵深半轴]`，与放样族 `radii` 同口径。 */
  readonly radii: readonly [number, number];
  readonly power?: number;
  /**
   * 正面压平量 `0..1`：沿中线把 +z 侧压下去，两侧保留。
   *
   * 回转体处处曲率相同，正脸是个滚圆的面——上面任何局部隆起都只会读成「鼓包上
   * 再鼓一块」。真实的脸正面是**扁**的、两侧是圆的，这个差就是「像不像脸」的分界。
   * 压平量随横向位置衰减（`|cos|` 越大压得越少），所以压出来的面与侧颊相切，不起折。
   */
  readonly flat?: number;
}

export interface ProfileMapSpec {
  readonly type: "profile";
  readonly stations: readonly ProfileStation[];
}

/** 控制网的一「行」：一条沿母线位置的剖面，`points` 按 `vColumns` 逐个给点。 */
export interface NetStation {
  readonly t: number;
  readonly points: readonly ParamPoint[];
}

/**
 * 控制点网映射。
 *
 * 与 `profile` 的根本差别不在「加不加位移」，而在**过渡由谁保证**：
 * `profile + field` 里每个基元是紧支撑衰减核，必须在边界归零，于是边界附近必然
 * 出现一圈曲率峰（硬光下就是「贴片轮廓」）；这里形状由控制点 + 双样条插值给出，
 * 样条在控制点之间是 C¹ 的，曲率沿整张皮连续变化，没有任何一处需要「收口」。
 *
 * 代价是网要有人给。好在它是可读的：每一列就是一条被设计过的剖面。
 */
export interface NetMapSpec {
  readonly type: "net";
  /** 至少 2 行；每行 `points` 数量必须相同。 */
  readonly stations: readonly NetStation[];
  /** 每列对应的 `v` 参数（升序、`[0,1)`）；省略则等分。允许非均匀，正面可加密。 */
  readonly vColumns?: readonly number[];
}

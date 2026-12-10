/**
 * 渲染场景契约：世界提交 RenderProxy，渲染侧负责剔除 / LOD / 实例化。
 *
 * 世界不直接往 THREE.Scene 里塞 mesh，也不在构建期决定"这一帧画什么"。
 * 本文件只含接口与纯 CPU 数学，不依赖 THREE / DOM。
 */

import type { Aabb } from "../math/aabb.js";
import type { Vec3 } from "../math/vec3.js";

export interface CameraSnapshot {
  readonly position: Vec3;
  readonly forward: Vec3;
  /** 垂直视角（弧度）。 */
  readonly fov: number;
  /** 宽 / 高。 */
  readonly aspect: number;
  readonly near: number;
  readonly far: number;
}

export interface RenderLodLevel {
  /** 进入该档的最小距离（米），由近到远排列。 */
  readonly distance: number;
  readonly triangles: number;
}

export interface RenderProxy {
  readonly id: string;
  readonly bounds: Aabb;
  readonly lod: readonly RenderLodLevel[];
  /**
   * 静态合批的分组键（材质签名 + 几何族）；预留给出图侧的实例化分桶，
   * 当前剔除实现不读它，留空等价于不可合批。
   */
  readonly batchKey?: string;
  setVisible(visible: boolean): void;
  setLod(level: number): void;
  dispose(): void;
}

export interface RenderSceneStats {
  readonly proxies: number;
  readonly visible: number;
  readonly lodCounts: readonly number[];
  readonly drawCalls: number;
}

export interface RenderScenePort {
  add(proxy: RenderProxy): void;
  remove(proxy: RenderProxy): void;
  /** 把可见 proxy 写入 out（复用数组，不分配）。 */
  cull(camera: CameraSnapshot, out: RenderProxy[]): void;
  stats(): RenderSceneStats;
}
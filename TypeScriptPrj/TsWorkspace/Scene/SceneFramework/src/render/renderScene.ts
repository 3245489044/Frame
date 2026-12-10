/**
 * CulledRenderScene —— 纯 CPU 数学的可见性 + LOD（W4 第一切片）。
 *
 * 不依赖 THREE：视锥直接从 CameraSnapshot 推导。
 * 约定 `fov` 为**垂直**视角，单位弧度；`aspect = 宽 / 高`。
 *
 * 剔除口径（保守）：
 *   把 AABB 与 6 个视锥平面做“正顶点（p-vertex）”测试——只有整盒完全落在
 *   某个平面外侧时才剔除。跨越近平面或侧面的盒子会被保留，宁多勿漏。
 *
 * LOD 口径：
 *   距离取相机位置到 AABB 中心（(min+max)/2）的欧氏距离；
 *   取 `lod` 中 `distance <= d` 的最后一档，空数组按 0 档。
 *
 * add/remove 幂等：
 *   以 `proxy.id` 为键。重复 add 同一 id 忽略（首个注册生效），
 *   需要替换时先 remove 再 add；remove 不存在的 id 为 no-op。
 *
 * stats.drawCalls 口径：
 *   暂等于 visible —— 每个可见 proxy 视作 1 个 draw call；
 *   实例化分桶会把同批次 proxy 合并后再细分（`RenderProxy.batchKey` 为预留入口）。
 */

import type { Aabb } from "../math/aabb.js";
import type { Vec3 } from "../math/vec3.js";
import type {
  CameraSnapshot,
  RenderLodLevel,
  RenderProxy,
  RenderScenePort,
  RenderSceneStats,
} from "./renderSceneContracts.js";

const PLANE_COUNT = 6;
const FRUSTUM_NEAR = 0;
const FRUSTUM_FAR = 1;
const FRUSTUM_LEFT = 2;
const FRUSTUM_RIGHT = 3;
const FRUSTUM_BOTTOM = 4;
const FRUSTUM_TOP = 5;

interface Plane {
  nx: number;
  ny: number;
  nz: number;
  /** 平面方程 n·x + d = 0；内侧满足 n·x + d >= 0。 */
  d: number;
}

function makePlanes(): Plane[] {
  const planes: Plane[] = [];
  for (let i = 0; i < PLANE_COUNT; i++) planes.push({ nx: 0, ny: 0, nz: 0, d: 0 });
  return planes;
}

/** 写入归一化平面；平面过点 (px, py, pz)，法线指向视锥内侧。 */
function writePlane(
  plane: Plane,
  nx: number,
  ny: number,
  nz: number,
  px: number,
  py: number,
  pz: number,
): void {
  const length = Math.hypot(nx, ny, nz);
  const inv = length > 1e-9 ? 1 / length : 0;
  nx *= inv;
  ny *= inv;
  nz *= inv;
  plane.nx = nx;
  plane.ny = ny;
  plane.nz = nz;
  plane.d = -(nx * px + ny * py + nz * pz);
}

/** 从相机快照推导 6 个视锥平面（法线朝内）。 */
function buildFrustum(camera: CameraSnapshot, planes: Plane[]): void {
  const position = camera.position;

  let fx = camera.forward.x;
  let fy = camera.forward.y;
  let fz = camera.forward.z;
  let forwardLength = Math.hypot(fx, fy, fz);
  if (!(forwardLength > 1e-9) || !Number.isFinite(forwardLength)) {
    fx = 0;
    fy = 0;
    fz = -1;
    forwardLength = 1;
  }
  fx /= forwardLength;
  fy /= forwardLength;
  fz /= forwardLength;

  // right = normalize(cross(forward, upRef))；forward 与世界上方向近平行时换参考轴。
  let upX = 0;
  let upY = 1;
  let upZ = 0;
  if (Math.abs(fy) > 0.9999) {
    upX = 0;
    upY = 0;
    upZ = 1;
  }
  let rx = fy * upZ - fz * upY;
  let ry = fz * upX - fx * upZ;
  let rz = fx * upY - fy * upX;
  const rightLength = Math.hypot(rx, ry, rz);
  if (rightLength > 1e-9) {
    const inv = 1 / rightLength;
    rx *= inv;
    ry *= inv;
    rz *= inv;
  } else {
    rx = 1;
    ry = 0;
    rz = 0;
  }

  // up = cross(right, forward)，与 forward/right 正交。
  const ux = ry * fz - rz * fy;
  const uy = rz * fx - rx * fz;
  const uz = rx * fy - ry * fx;

  const fov = Number.isFinite(camera.fov)
    ? Math.min(Math.max(camera.fov, 1e-4), Math.PI - 1e-4)
    : Math.PI / 2;
  const tanV = Math.tan(fov / 2);
  const aspect = Number.isFinite(camera.aspect) && camera.aspect > 1e-6 ? camera.aspect : 1;
  const tanH = tanV * aspect;

  const near = Number.isFinite(camera.near) ? Math.max(camera.near, 0) : 0;
  const far = Number.isFinite(camera.far) ? camera.far : Number.POSITIVE_INFINITY;

  // 近 / 远平面：法线分别沿 forward 与 -forward。
  writePlane(
    planes[FRUSTUM_NEAR],
    fx,
    fy,
    fz,
    position.x + fx * near,
    position.y + fy * near,
    position.z + fz * near,
  );
  writePlane(
    planes[FRUSTUM_FAR],
    -fx,
    -fy,
    -fz,
    position.x + fx * far,
    position.y + fy * far,
    position.z + fz * far,
  );

  // 四个侧面都过相机位置；法线由 forward/right/up 组合得到，指向内侧。
  writePlane(
    planes[FRUSTUM_LEFT],
    tanH * fx + rx,
    tanH * fy + ry,
    tanH * fz + rz,
    position.x,
    position.y,
    position.z,
  );
  writePlane(
    planes[FRUSTUM_RIGHT],
    tanH * fx - rx,
    tanH * fy - ry,
    tanH * fz - rz,
    position.x,
    position.y,
    position.z,
  );
  writePlane(
    planes[FRUSTUM_BOTTOM],
    tanV * fx + ux,
    tanV * fy + uy,
    tanV * fz + uz,
    position.x,
    position.y,
    position.z,
  );
  writePlane(
    planes[FRUSTUM_TOP],
    tanV * fx - ux,
    tanV * fy - uy,
    tanV * fz - uz,
    position.x,
    position.y,
    position.z,
  );
}

/**
 * 保守 AABB / 视锥相交：对每个平面取沿法线最远的角点（p-vertex），
 * 只有该角点也在平面外侧时才判定整盒不可见。
 */
function isAabbVisible(bounds: Aabb, planes: Plane[]): boolean {
  for (let i = 0; i < PLANE_COUNT; i++) {
    const plane = planes[i];
    const px = plane.nx >= 0 ? bounds.max.x : bounds.min.x;
    const py = plane.ny >= 0 ? bounds.max.y : bounds.min.y;
    const pz = plane.nz >= 0 ? bounds.max.z : bounds.min.z;
    if (plane.nx * px + plane.ny * py + plane.nz * pz + plane.d < 0) return false;
  }
  return true;
}

/** 相机位置到 AABB 中心的距离平方，用于 LOD 选择。 */
function distanceSqToCenter(position: Vec3, bounds: Aabb): number {
  const dx = (bounds.min.x + bounds.max.x) * 0.5 - position.x;
  const dy = (bounds.min.y + bounds.max.y) * 0.5 - position.y;
  const dz = (bounds.min.z + bounds.max.z) * 0.5 - position.z;
  return dx * dx + dy * dy + dz * dz;
}

/** 取 distance <= d 的最后一档；空数组或都不满足时为 0 档。 */
function selectLod(lod: readonly RenderLodLevel[], distanceSq: number): number {
  let level = 0;
  for (let i = 0; i < lod.length; i++) {
    const threshold = lod[i].distance;
    if (threshold * threshold <= distanceSq) level = i;
  }
  return level;
}

export class CulledRenderScene implements RenderScenePort {
  private readonly proxies = new Map<string, RenderProxy>();
  private readonly planes = makePlanes();
  private readonly lodCounts: number[] = [0];
  private maxLodLevels = 0;
  private visibleCount = 0;

  add(proxy: RenderProxy): void {
    if (this.proxies.has(proxy.id)) return;
    this.proxies.set(proxy.id, proxy);
    if (proxy.lod.length > this.maxLodLevels) {
      this.maxLodLevels = proxy.lod.length;
      this.resizeLodCounts();
    }
  }

  remove(proxy: RenderProxy): void {
    if (!this.proxies.delete(proxy.id)) return;
    let max = 0;
    for (const registered of this.proxies.values()) {
      if (registered.lod.length > max) max = registered.lod.length;
    }
    this.maxLodLevels = max;
    this.resizeLodCounts();
  }

  cull(camera: CameraSnapshot, out: RenderProxy[]): void {
    out.length = 0;
    buildFrustum(camera, this.planes);

    const lodCounts = this.lodCounts;
    lodCounts.fill(0);

    let visible = 0;
    for (const proxy of this.proxies.values()) {
      if (!isAabbVisible(proxy.bounds, this.planes)) {
        proxy.setVisible(false);
        continue;
      }
      const level = selectLod(proxy.lod, distanceSqToCenter(camera.position, proxy.bounds));
      proxy.setVisible(true);
      proxy.setLod(level);
      lodCounts[level]++;
      out.push(proxy);
      visible++;
    }
    this.visibleCount = visible;
  }

  stats(): RenderSceneStats {
    return {
      proxies: this.proxies.size,
      visible: this.visibleCount,
      lodCounts: [...this.lodCounts],
      drawCalls: this.visibleCount,
    };
  }

  private resizeLodCounts(): void {
    const desired = this.maxLodLevels > 0 ? this.maxLodLevels : 1;
    while (this.lodCounts.length < desired) this.lodCounts.push(0);
    if (this.lodCounts.length > desired) this.lodCounts.length = desired;
  }
}
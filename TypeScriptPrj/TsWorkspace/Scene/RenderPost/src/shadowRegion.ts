/**
 * 阴影活跃区：判断"某个投影体是否有可能把影子落在屏幕里"。
 *
 * 用途是**省掉整次阴影重算**，而不是省 draw call：阴影 pass 每刷新一次就要把全场投影体
 * 再画一遍（本工程 spawn 机位 1,726 draws / 4.1 M 三角形），而这个刷新本来是按
 * "有会动的东西"触发的——敌人可能在 100 米外、或隔着两栋楼，它的影子根本不会出现在
 * 当前画面里，这一次重算就是纯粹的浪费。
 *
 * 判据为什么是**无损**的：
 *
 * 影子落在接收面上的点，与投影体本身在"光的坐标系"里共享同一组 xy——沿光线方向平移
 * 只改变光的 z，不改变光的 xy。所以：
 *
 * - 把**当前所有可见接收面**（主相机 + 镜像相机两个视锥的 8 个角点）变换到光的坐标系，
 *   取它们 xy 的包围盒；
 * - 再取阴影相机的 z 范围（`near..far`，所有被 three 渲染的投影体都在这个范围内）；
 * - 两者相乘得到一个盒子：**任何影子上屏的投影体都不可能在这个盒子外面**。
 *
 * 于是"盒子里没有会动的投影体" ⇒ 这一帧重算阴影得到的贴图与不重算完全一样 ⇒ 跳过即可，
 * 像素不会变。盒子对 z 用满量程是保守的（宁可多算一帧），xy 用可见接收面则很紧。
 */

import * as THREE from 'three';

const CORNER_SIGNS: readonly (readonly [number, number, number])[] = [
  [-1, -1, -1], [1, -1, -1], [-1, 1, -1], [1, 1, -1],
  [-1, -1, 1], [1, -1, 1], [-1, 1, 1], [1, 1, 1],
];

/** 取相机视锥 8 个角点的世界坐标（近平面 z=-1、远平面 z=+1），写入 `out[offset..offset+8]`。 */
function frustumCorners(camera: THREE.Camera, out: THREE.Vector3[], offset = 0): void {
  const inv = new THREE.Matrix4().multiplyMatrices(camera.matrixWorld, camera.projectionMatrixInverse);
  for (let i = 0; i < 8; i += 1) {
    const [sx, sy, sz] = CORNER_SIGNS[i];
    const point = out[offset + i] ?? new THREE.Vector3();
    point.set(sx, sy, sz).applyMatrix4(inv);
    out[offset + i] = point;
  }
}

export class ShadowRegion {
  /** 光的坐标系（阴影相机世界矩阵的逆）。 */
  private readonly lightView = new THREE.Matrix4();
  private minX = 0;
  private maxX = 0;
  private minY = 0;
  private maxY = 0;
  private zMin = 0;
  private zMax = 0;
  private valid = false;
  private receiverMinX = Infinity;
  private receiverMaxX = -Infinity;
  private receiverMinY = Infinity;
  private receiverMaxY = -Infinity;
  private receiverCount = 0;
  private readonly corners: THREE.Vector3[] = [];
  private readonly probe = new THREE.Vector3();

  /**
   * 用当前视锥（可再叠加一个"关于 y = mirrorY 的镜像视锥"）与太阳阴影相机重建盒子。
   *
   * 传 `mirrorY` 是为了平面反射：反射里出现的接收面是**镜像世界**（y 取负），它们在光的
   * 坐标系里 xy 与主视锥不同；把角点再镜像一遍就同时覆盖两套接收面，仍然无损（只会更保守）。
   */
  update(
    camera: THREE.Camera,
    light: THREE.DirectionalLight,
    mirrorY?: number,
  ): void {
    const shadowCamera = light.shadow.camera;
    // 与 three 的 ShadowMap 同一套姿态：相机放在光源位置、看向目标；先算一次矩阵，
    // 之后 ShadowMap 自己还会再算一次（重复计算无副作用）。
    shadowCamera.position.copy(light.getWorldPosition(new THREE.Vector3()));
    shadowCamera.lookAt(light.target.getWorldPosition(new THREE.Vector3()));
    shadowCamera.updateMatrixWorld(true);
    this.lightView.copy(shadowCamera.matrixWorld).invert();

    frustumCorners(camera, this.corners, 0);
    const count = mirrorY === undefined ? 8 : 16;
    if (mirrorY !== undefined) {
      for (let i = 0; i < 8; i += 1) {
        const src = this.corners[i];
        const dst = this.corners[8 + i] ?? new THREE.Vector3();
        dst.set(src.x, 2 * mirrorY - src.y, src.z);
        this.corners[8 + i] = dst;
      }
    }

    let minX = Infinity;
    let maxX = -Infinity;
    let minY = Infinity;
    let maxY = -Infinity;
    for (let i = 0; i < count; i += 1) {
      this.probe.copy(this.corners[i]).applyMatrix4(this.lightView);
      minX = Math.min(minX, this.probe.x);
      maxX = Math.max(maxX, this.probe.x);
      minY = Math.min(minY, this.probe.y);
      maxY = Math.max(maxY, this.probe.y);
    }
    this.minX = minX;
    this.maxX = maxX;
    this.minY = minY;
    this.maxY = maxY;
    // z 用阴影相机满量程：任何被 three 渲染的投影体都落在 [near, far] 内（相机看向 -Z）。
    this.zMin = -shadowCamera.far;
    this.zMax = -shadowCamera.near;
    this.valid = count > 0;
  }

  /**
   * 开始一轮"按真实接收面收窄"的统计：之后用 `addReceiver` 喂视锥内可见的接收面，
   * `end` 时若有接收面就改用它们的包围盒（比整条视锥紧得多），否则退回视锥口径。
   */
  begin(): void {
    this.receiverMinX = Infinity;
    this.receiverMaxX = -Infinity;
    this.receiverMinY = Infinity;
    this.receiverMaxY = -Infinity;
    this.receiverCount = 0;
  }

  /** 喂一个"可见接收面"的包围球（世界坐标）；它的 xy 就是影子可能落到的范围。 */
  addReceiver(center: THREE.Vector3, radius: number): void {
    this.probe.copy(center).applyMatrix4(this.lightView);
    this.receiverMinX = Math.min(this.receiverMinX, this.probe.x - radius);
    this.receiverMaxX = Math.max(this.receiverMaxX, this.probe.x + radius);
    this.receiverMinY = Math.min(this.receiverMinY, this.probe.y - radius);
    this.receiverMaxY = Math.max(this.receiverMaxY, this.probe.y + radius);
    this.receiverCount += 1;
  }

  /** 结束统计：有接收面就用接收面的范围，没有就保留 `update()` 算出的视锥范围。 */
  end(): void {
    if (this.receiverCount === 0) return;
    this.minX = this.receiverMinX;
    this.maxX = this.receiverMaxX;
    this.minY = this.receiverMinY;
    this.maxY = this.receiverMaxY;
  }

  /**
   * 点（可带半径）是否可能把影子投到屏幕上。
   *
   * `radius` 用来把"投影体本身有体积"这件事吃掉：半径加大后仍然判定在外面的，才真的
   * 不可能上屏。判定失败（还没 update 过）时返回 true——宁可多算一次阴影，也不要漏。
   */
  contains(point: THREE.Vector3, radius = 0): boolean {
    if (!this.valid) return true;
    this.probe.copy(point).applyMatrix4(this.lightView);
    const { x, y, z } = this.probe;
    if (x < this.minX - radius || x > this.maxX + radius) return false;
    if (y < this.minY - radius || y > this.maxY + radius) return false;
    if (z < this.zMin - radius || z > this.zMax + radius) return false;
    return true;
  }

  /** 给定一批会动的投影体位置，其中是否有任何一个可能上屏。 */
  anyRelevant(points: readonly { x: number; y: number; z: number }[], radius = 1.2): boolean {
    if (!this.valid) return true;
    for (const p of points) {
      this.probe.set(p.x, p.y, p.z).applyMatrix4(this.lightView);
      if (
        this.probe.x >= this.minX - radius && this.probe.x <= this.maxX + radius &&
        this.probe.y >= this.minY - radius && this.probe.y <= this.maxY + radius &&
        this.probe.z >= this.zMin - radius && this.probe.z <= this.zMax + radius
      ) return true;
    }
    return false;
  }
}

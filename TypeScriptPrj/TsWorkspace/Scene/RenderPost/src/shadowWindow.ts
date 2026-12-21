/**
 * 阴影窗口：把太阳阴影相机从"整张图的包围盒"收成"观察者周围的一个方盒"。
 *
 * 为什么需要：平行光的阴影贴图是一张固定分辨率的正交图，覆盖面越大，单位面积分到的
 * 像素越少；而 three 的阴影 pass 只按**阴影相机视锥**剔除，不按主相机剔除。于是当阴影
 * 相机罩住整张图时，每刷新一次阴影就要把全图的投影体都提交一遍——本工程实测
 * 主相机视锥内 2,569 次，阴影遍 6,098 次，差 2.4 倍。这与"合批"是两个独立维度：
 * 合批减少的是单个视锥内的提交，窗口减少的是视锥本身的体积。
 *
 * 代价是**窗口外的物体不投影**。所以半径是显式参数，默认 0（= 不启用，保持整图覆盖），
 * 由调用方按画质档位决定；需要"远处的影子"时把半径调大或调回 0 即可，没有隐藏状态。
 *
 * 抖动抑制：窗口每帧跟着观察者走，若直接取整世界坐标，纹素网格会随移动滑动，
 * 影子边缘出现"爬行"。这里把中心点吸附到**光空间的纹素网格**上（见 `snapToTexel`），
 * 相机平移时纹素对齐保持不变，只有超过一个纹素才跳一格。
 */

import * as THREE from "three";

const UP = new THREE.Vector3(0, 1, 0);

export class ShadowWindow {
  private radius = 0;
  /** 光的方向（由光源指向目标，单位向量）；第一次 `apply` 时从光源姿态里取。 */
  private readonly direction = new THREE.Vector3(0, -1, 0);
  private hasDirection = false;
  private readonly right = new THREE.Vector3();
  private readonly up = new THREE.Vector3();
  private readonly center = new THREE.Vector3();
  private readonly probe = new THREE.Vector3();

  /** 覆盖半径（米）：阴影相机在光空间里覆盖 ±radius。0 = 不启用。 */
  get windowRadius(): number {
    return this.radius;
  }

  get enabled(): boolean {
    return this.radius > 0;
  }

  /** 覆盖边长（米）：软阴影 chunk 按这个值换算世界空间核大小。 */
  get windowSize(): number {
    return this.radius * 2;
  }

  setRadius(radius: number): void {
    this.radius = Math.max(0, radius);
  }

  /**
   * 把光源摆到 `focus` 上方并收窄正交范围。
   *
   * 返回是否真的改写了光源：`false` 时调用方应保持原有（整图）姿态，
   * 这样"窗口关掉"是逐帧可逆的，而不是只在初始化时选一次。
   */
  apply(focus: THREE.Vector3, sun: THREE.DirectionalLight, mapSize: number): boolean {
    if (this.radius <= 0) return false;
    if (!this.hasDirection) {
      this.direction.copy(sun.position).sub(sun.target.position);
      if (this.direction.lengthSq() < 1e-8) this.direction.set(0, -1, 0);
      this.direction.normalize();
      this.hasDirection = true;
    }

    // 光空间基：`right/up` 与 three 的阴影相机对齐（看向 -direction）。
    this.right.copy(UP).cross(this.direction);
    if (this.right.lengthSq() < 1e-8) this.right.set(1, 0, 0);
    this.right.normalize();
    this.up.copy(this.direction).cross(this.right).normalize();

    const texels = Math.max(1, mapSize);
    const texelWorld = (this.radius * 2) / texels;
    this.snapToTexel(focus, texelWorld);

    // 光源离焦点的距离只需"够远 + 覆盖竖直方向"，正交相机的深度不影响透视。
    const distance = this.radius * 2 + 200;
    sun.target.position.copy(this.center);
    sun.position.copy(this.center).addScaledVector(this.direction, distance);

    const camera = sun.shadow.camera;
    camera.left = -this.radius;
    camera.right = this.radius;
    camera.bottom = -this.radius;
    camera.top = this.radius;
    camera.near = 1;
    camera.far = distance + this.radius * 2 + 200;
    camera.updateProjectionMatrix();

    sun.target.updateMatrixWorld(true);
    sun.updateMatrixWorld(true);
    camera.updateMatrixWorld(true);
    return true;
  }

  /** 把中心点吸附到光空间的纹素网格：位置变化不足一个纹素时，中心保持不动。 */
  private snapToTexel(focus: THREE.Vector3, texelWorld: number): void {
    if (!(texelWorld > 0)) {
      this.center.copy(focus);
      return;
    }
    const a = focus.dot(this.right);
    const b = focus.dot(this.up);
    const snappedA = Math.round(a / texelWorld) * texelWorld;
    const snappedB = Math.round(b / texelWorld) * texelWorld;
    this.probe.copy(this.right).multiplyScalar(snappedA - a);
    this.center.copy(focus).add(this.probe);
    this.probe.copy(this.up).multiplyScalar(snappedB - b);
    this.center.add(this.probe);
  }

  /** 光的方向（诊断用：窗口是否用了预期的太阳角度）。 */
  get sunDirection(): THREE.Vector3 {
    return this.direction.clone();
  }

  /**
   * 当前窗口状态快照：宿主（阴影候选预筛）按同一组光空间基把投影体排除到窗口外。
   * 未 `apply` 过时基向量为 0，`active` 仍按半径 > 0 报告；消费方应回退世界轴判据。
   */
  state(): {
    readonly active: boolean;
    readonly radius: number;
    readonly center: { readonly x: number; readonly y: number; readonly z: number };
    readonly right: { readonly x: number; readonly y: number; readonly z: number };
    readonly up: { readonly x: number; readonly y: number; readonly z: number };
  } {
    return {
      active: this.radius > 0,
      radius: this.radius,
      center: { x: this.center.x, y: this.center.y, z: this.center.z },
      right: { x: this.right.x, y: this.right.y, z: this.right.z },
      up: { x: this.up.x, y: this.up.y, z: this.up.z },
    };
  }
}
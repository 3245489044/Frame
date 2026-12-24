import type * as THREE from 'three';

/**
 * 平面反射写入口。
 *
 * 由调用方创建并绑定到自己的地面/水面材质（材质与着色器归产品所有），
 * 后处理管线每帧写入镜像矩阵与反射纹理，管线不创建、不持有它。
 * 不提供该入口时，管线跳过平面反射整段渲染。
 */
export interface PlanarReflectionSink {
  readonly tReflect: { value: THREE.Texture | null };
  readonly uMirrorVP: { value: THREE.Matrix4 };
  readonly uReflectOn: { value: number };
  /**
   * 镜面高度 y（可选；缺省 0 = 旧行为 y=0）。
   * 管线据此把镜像相机放到 `2·planeY − camY`：世界海面 = −0.85，空岛湖面 = waterY（≈0.35）。
   * 单一 sink 只有一个平面：同图多水面由调用方决定谁写（后写者生效）。
   */
  readonly uPlaneY?: { value: number };
}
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
}
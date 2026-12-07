import * as THREE from 'three';

import type { RigBuild } from './skeleton.js';

export interface SkinnedModelOptions {
  castShadow?: boolean;
  receiveShadow?: boolean;
  /** 骨骼动画会超出绑定姿态，必须给保守包围体，参考实现同样手动设置。 */
  radius?: number;
  center?: [number, number, number];
}

export interface SkinnedModel {
  group: THREE.Group;
  mesh: THREE.SkinnedMesh;
  bones: Record<string, THREE.Bone>;
  skeleton: THREE.Skeleton;
}

/**
 * 蒙皮模型装配器：参考实现 z5 的通用版本。
 * 输入骨架编译结果与“材质槽 → 材质”的映射，输出可直接加入场景的 SkinnedMesh。
 */
export function buildSkinnedModel(
  rig: RigBuild,
  materials: Record<string, THREE.Material>,
  options: SkinnedModelOptions = {},
): SkinnedModel {
  const boneObjects = rig.bones.map((bone) => {
    const object = new THREE.Bone();
    object.name = bone.name;
    object.position.set(bone.local[0], bone.local[1], bone.local[2]);
    return object;
  });
  for (const bone of rig.bones) {
    if (bone.parent >= 0) boneObjects[bone.parent].add(boneObjects[bone.index]);
  }

  const group = new THREE.Group();
  group.name = 'rig';
  const mesh = new THREE.SkinnedMesh(
    rig.geometry,
    rig.slots.map((slot) => {
      const material = materials[slot];
      if (!material) throw new Error(`rig: missing material slot ${slot}`);
      return material;
    }),
  );
  mesh.castShadow = options.castShadow ?? true;
  mesh.receiveShadow = options.receiveShadow ?? true;
  group.add(mesh);

  for (const bone of rig.bones) {
    if (bone.parent < 0) mesh.add(boneObjects[bone.index]);
  }
  group.updateMatrixWorld(true);

  const skeleton = new THREE.Skeleton(boneObjects);
  mesh.bind(skeleton);

  const radius = options.radius ?? 1.5;
  const center = options.center ?? [0, 0.6, 0];
  mesh.boundingSphere = new THREE.Sphere(new THREE.Vector3(...center), radius);
  mesh.boundingBox = new THREE.Box3(
    new THREE.Vector3(center[0] - radius, center[1] - radius, center[2] - radius),
    new THREE.Vector3(center[0] + radius, center[1] + radius, center[2] + radius),
  );

  const bones: Record<string, THREE.Bone> = {};
  for (const object of boneObjects) bones[object.name] = object;

  return { group, mesh, bones, skeleton };
}

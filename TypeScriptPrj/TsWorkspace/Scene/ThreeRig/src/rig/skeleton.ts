import * as THREE from 'three';
import { mergeGeometries } from 'three/examples/jsm/utils/BufferGeometryUtils.js';

import type { Vec3 } from './primitives.js';

export interface RigBone {
  name: string;
  parent: number;
  local: [number, number, number];
  world: [number, number, number];
  index: number;
}

export interface RigBuild {
  geometry: THREE.BufferGeometry;
  slots: string[];
  bones: RigBone[];
  triangles: number;
}

/**
 * 骨架 + 零件编译器：参考实现 Oh 的通用版本。
 *
 * 零件在“所属骨骼的绑定姿态”处建模，add() 会把它平移到绑定世界坐标，
 * 并写入 skinIndex / skinWeight / 顶点 AO。build() 按材质槽合并成一个几何体。
 * 一个模型只使用一个骨骼权重（刚性蒙皮），与参考实现一致。
 */
export class SkeletonBuilder {
  readonly bones: RigBone[] = [];
  readonly boneIndex = new Map<string, number>();
  private readonly slots = new Map<string, THREE.BufferGeometry[]>();
  private readonly order: string[] = [];

  bone(
    name: string,
    parent: string | null = null,
    x = 0,
    y = 0,
    z = 0,
  ): RigBone {
    const parentBone = parent ? this.bones[this.boneIndex.get(parent) ?? -1] : undefined;
    if (parent && !parentBone) throw new Error(`rig: unknown parent bone ${parent}`);
    if (this.boneIndex.has(name)) throw new Error(`rig: duplicate bone ${name}`);

    const bone: RigBone = {
      name,
      parent: parentBone ? parentBone.index : -1,
      local: [x, y, z],
      world: [
        x + (parentBone ? parentBone.world[0] : 0),
        y + (parentBone ? parentBone.world[1] : 0),
        z + (parentBone ? parentBone.world[2] : 0),
      ],
      index: this.bones.length,
    };
    this.boneIndex.set(name, bone.index);
    this.bones.push(bone);
    return bone;
  }

  /**
   * 把几何体绑到骨骼。
   * tint 会写入顶点色（参考实现用顶点色区分壳体/金属明度），
   * bakeAO 会按法线朝上程度压暗，形成廉价但有效的接触阴影。
   */
  add(
    slot: string,
    boneName: string,
    source: THREE.BufferGeometry,
    tint: Vec3 = [1, 1, 1],
    bakeAO = true,
  ): this {
    const bone = this.bones[this.boneIndex.get(boneName) ?? -1];
    if (!bone) throw new Error(`rig: unknown bone ${boneName}`);

    const geometry = source.clone();
    if (!geometry.attributes.normal) geometry.computeVertexNormals();
    for (const attribute of Object.keys(geometry.attributes)) {
      if (attribute !== 'position' && attribute !== 'normal' && attribute !== 'uv') {
        geometry.deleteAttribute(attribute);
      }
    }
    if (!geometry.attributes.uv) {
      geometry.setAttribute(
        'uv',
        new THREE.BufferAttribute(
          new Float32Array((geometry.attributes.position as THREE.BufferAttribute).count * 2),
          2,
        ),
      );
    }

    geometry.translate(bone.world[0], bone.world[1], bone.world[2]);

    const position = geometry.attributes.position as THREE.BufferAttribute;
    const normal = geometry.attributes.normal as THREE.BufferAttribute;
    const count = position.count;
    const colors = new Float32Array(count * 3);
    const skinIndex = new Uint16Array(count * 4);
    const skinWeight = new Float32Array(count * 4);

    for (let i = 0; i < count; i++) {
      const shade = bakeAO ? 0.74 + 0.26 * (normal.getY(i) * 0.5 + 0.5) : 1;
      colors[i * 3] = tint[0] * shade;
      colors[i * 3 + 1] = tint[1] * shade;
      colors[i * 3 + 2] = tint[2] * shade;
      skinIndex[i * 4] = bone.index;
      skinWeight[i * 4] = 1;
    }

    geometry.setAttribute('color', new THREE.BufferAttribute(colors, 3));
    geometry.setAttribute('skinIndex', new THREE.Uint16BufferAttribute(skinIndex, 4));
    geometry.setAttribute('skinWeight', new THREE.BufferAttribute(skinWeight, 4));

    let list = this.slots.get(slot);
    if (!list) {
      list = [];
      this.slots.set(slot, list);
      this.order.push(slot);
    }
    list.push(geometry);
    return this;
  }

  build(slots?: readonly string[]): RigBuild {
    const used = (slots ? [...slots] : this.order).filter((slot) => {
      const list = this.slots.get(slot);
      return !!list && list.length > 0;
    });
    if (used.length === 0) throw new Error('rig: no geometry');

    const perSlot = used.map((slot) => {
      const list = (this.slots.get(slot) ?? []).map((geometry) =>
        geometry.index ? geometry.toNonIndexed() : geometry,
      );
      const merged = mergeGeometries(list, false);
      if (!merged) throw new Error(`rig: failed to merge slot ${slot}`);
      return merged;
    });

    // 跨槽合并必须生成 groups，SkinnedMesh 才能按材质槽分别渲染。
    const geometry = mergeGeometries(perSlot, true);
    if (!geometry) throw new Error('rig: failed to merge slots');
    geometry.computeBoundingSphere();
    geometry.computeBoundingBox();

    return {
      geometry,
      slots: used,
      bones: this.bones,
      triangles: (geometry.attributes.position as THREE.BufferAttribute).count / 3,
    };
  }
}

/**
 * 碰撞输出端。框架只负责把 ScenePlan.colliders 交出去，具体接入哪个物理世界
 * 由调用方决定（通常是 AabbPhysicsWorld）。
 *
 * add / addCenter 都返回登记后的 AABB，便于构建器直接拿到实际碰撞体。
 */

import type { Aabb, AabbPhysicsWorld } from "scene-framework";

export interface ColliderSink {
  add(collider: Aabb): Aabb;
  addCenter(center: { x: number; y: number; z: number }, size: { x: number; y: number; z: number }): Aabb;
}

/** 写入核心 AabbPhysicsWorld。 */
export class AabbPhysicsSink implements ColliderSink {
  constructor(private readonly world: AabbPhysicsWorld) {}

  add(collider: Aabb): Aabb {
    return this.world.addBox(collider.min, collider.max);
  }

  addCenter(center: { x: number; y: number; z: number }, size: { x: number; y: number; z: number }): Aabb {
    return this.world.addBoxCenter(center, size);
  }
}

/** 只收集不接入，适合测试或延迟构建物理世界。 */
export class ArrayColliderSink implements ColliderSink {
  readonly colliders: Aabb[] = [];

  add(collider: Aabb): Aabb {
    const copy = {
      min: { ...collider.min },
      max: { ...collider.max },
    };
    this.colliders.push(copy);
    return copy;
  }

  addCenter(center: { x: number; y: number; z: number }, size: { x: number; y: number; z: number }): Aabb {
    return this.add({
      min: {
        x: center.x - size.x / 2,
        y: center.y - size.y / 2,
        z: center.z - size.z / 2,
      },
      max: {
        x: center.x + size.x / 2,
        y: center.y + size.y / 2,
        z: center.z + size.z / 2,
      },
    });
  }
}

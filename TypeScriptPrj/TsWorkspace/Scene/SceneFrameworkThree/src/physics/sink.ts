/**
 * 碰撞输出端。框架只负责把 ScenePlan.colliders 交出去，具体接入哪个物理世界
 * 由调用方决定（通常是 AabbPhysicsWorld）。
 */

import type { Aabb, AabbPhysicsWorld } from "scene-framework";

export interface ColliderSink {
  add(collider: Aabb): void;
}

/** 写入核心 AabbPhysicsWorld。 */
export class AabbPhysicsSink implements ColliderSink {
  constructor(private readonly world: AabbPhysicsWorld) {}

  add(collider: Aabb): void {
    this.world.addBox(collider.min, collider.max);
  }
}

/** 只收集不接入，适合测试或延迟构建物理世界。 */
export class ArrayColliderSink implements ColliderSink {
  readonly colliders: Aabb[] = [];

  add(collider: Aabb): void {
    this.colliders.push({
      min: { ...collider.min },
      max: { ...collider.max },
    });
  }
}

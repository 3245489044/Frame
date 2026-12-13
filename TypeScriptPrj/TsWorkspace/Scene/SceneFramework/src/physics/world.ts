/**
 * AABB 物理世界：纯数值的盒集合碰撞与射线查询。
 *
 * 语义与 Saltline 现有 Physics 保持一致，便于逐段迁移：
 * - move 逐轴推进并原地修正 pos / vel；
 * - removeBoxes 按对象身份移除，重复移除安全；
 * - raycast 用 slab 法取最近交点。
 * 不依赖 THREE，可在 Node 中直接测试。
 */

import type { Aabb } from "../math/aabb.js";
import { PHYS_EPS } from "../math/num.js";
import { type Vec3, vec3 } from "../math/vec3.js";

export interface MoveResult {
  onGround: boolean;
  hitWall: boolean;
  ceiling: boolean;
}

export interface RayHit {
  point: Vec3;
  normal: Vec3;
  distance: number;
}

const EPS = PHYS_EPS;

export class AabbPhysicsWorld {
  readonly boxes: Aabb[] = [];

  addBox(min: Vec3, max: Vec3): Aabb {
    const box: Aabb = {
      min: vec3(min.x, min.y, min.z),
      max: vec3(max.x, max.y, max.z),
    };
    this.boxes.push(box);
    return box;
  }

  addBoxCenter(center: Vec3, size: Vec3): Aabb {
    const halfX = size.x / 2;
    const halfY = size.y / 2;
    const halfZ = size.z / 2;
    return this.addBox(
      vec3(center.x - halfX, center.y - halfY, center.z - halfZ),
      vec3(center.x + halfX, center.y + halfY, center.z + halfZ),
    );
  }

  /** 直接加入已有的 AABB（例如 ScenePlan.colliders）。 */
  addAabb(box: Aabb): Aabb {
    return this.addBox(box.min, box.max);
  }

  clear(): void {
    this.boxes.length = 0;
  }

  /** 按对象身份移除某个关卡拥有的盒子；重复移除是安全的。 */
  removeBoxes(owned: readonly Aabb[]): void {
    if (owned.length === 0) return;
    const remove = new Set(owned);
    for (let index = this.boxes.length - 1; index >= 0; index--) {
      if (remove.has(this.boxes[index])) this.boxes.splice(index, 1);
    }
  }

  /** 玩家/敌人盒子逐轴推出。原地修改 pos 与 vel，返回碰撞标志。 */
  move(
    pos: Vec3,
    delta: Vec3,
    vel: Vec3,
    halfXZ: number,
    height: number,
  ): MoveResult {
    let onGround = false;
    let hitWall = false;
    let ceiling = false;

    pos.y += delta.y;
    for (const box of this.boxes) {
      if (!this.overlaps(pos, halfXZ, height, box)) continue;
      if (delta.y <= 0) {
        pos.y = box.max.y;
        vel.y = 0;
        onGround = true;
      } else {
        pos.y = box.min.y - height;
        vel.y = 0;
        ceiling = true;
      }
    }

    pos.x += delta.x;
    for (const box of this.boxes) {
      if (!this.overlaps(pos, halfXZ, height, box)) continue;
      pos.x = delta.x > 0 ? box.min.x - halfXZ : box.max.x + halfXZ;
      vel.x = 0;
      hitWall = true;
    }

    pos.z += delta.z;
    for (const box of this.boxes) {
      if (!this.overlaps(pos, halfXZ, height, box)) continue;
      pos.z = delta.z > 0 ? box.min.z - halfXZ : box.max.z + halfXZ;
      vel.z = 0;
      hitWall = true;
    }

    return { onGround, hitWall, ceiling };
  }

  overlaps(pos: Vec3, halfXZ: number, height: number, box: Aabb): boolean {
    return (
      pos.x + halfXZ > box.min.x &&
      pos.x - halfXZ < box.max.x &&
      pos.z + halfXZ > box.min.z &&
      pos.z - halfXZ < box.max.z &&
      pos.y + height > box.min.y &&
      pos.y < box.max.y
    );
  }

  /** 射线与所有盒子求最近交点。 */
  raycast(origin: Vec3, dir: Vec3, maxDist: number): RayHit | null {
    let best: RayHit | null = null;
    const invX = 1 / (dir.x || EPS);
    const invY = 1 / (dir.y || EPS);
    const invZ = 1 / (dir.z || EPS);

    for (const box of this.boxes) {
      let t1 = (box.min.x - origin.x) * invX;
      let t2 = (box.max.x - origin.x) * invX;
      let tmin = Math.min(t1, t2);
      let tmax = Math.max(t1, t2);
      let axis = 0;

      t1 = (box.min.y - origin.y) * invY;
      t2 = (box.max.y - origin.y) * invY;
      let nmin = Math.min(t1, t2);
      let nmax = Math.max(t1, t2);
      if (nmin > tmin) {
        tmin = nmin;
        axis = 1;
      }
      tmax = Math.min(tmax, nmax);

      t1 = (box.min.z - origin.z) * invZ;
      t2 = (box.max.z - origin.z) * invZ;
      nmin = Math.min(t1, t2);
      nmax = Math.max(t1, t2);
      if (nmin > tmin) {
        tmin = nmin;
        axis = 2;
      }
      tmax = Math.min(tmax, nmax);

      if (tmax < 0 || tmin > tmax || tmin > maxDist || tmin < 0) continue;
      if (best && tmin >= best.distance) continue;

      const normal = vec3();
      if (axis === 0) normal.x = dir.x > 0 ? -1 : 1;
      else if (axis === 1) normal.y = dir.y > 0 ? -1 : 1;
      else normal.z = dir.z > 0 ? -1 : 1;

      best = {
        point: vec3(origin.x + dir.x * tmin, origin.y + dir.y * tmin, origin.z + dir.z * tmin),
        normal,
        distance: tmin,
      };
    }
    return best;
  }

  lineOfSight(from: Vec3, to: Vec3): boolean {
    const dir = vec3(to.x - from.x, to.y - from.y, to.z - from.z);
    const distance = Math.hypot(dir.x, dir.y, dir.z);
    if (distance < 1e-3) return true;
    dir.x /= distance;
    dir.y /= distance;
    dir.z /= distance;
    const hit = this.raycast(from, dir, distance);
    return !hit || hit.distance >= distance - 0.05;
  }

  /** 从某点向下找地面高度（敌人落地用）。 */
  groundBelow(x: number, z: number, fromY: number): number {
    let best = 0;
    for (const box of this.boxes) {
      if (x < box.min.x || x > box.max.x || z < box.min.z || z > box.max.z) continue;
      if (box.max.y <= fromY + 0.01 && box.max.y > best) best = box.max.y;
    }
    return best;
  }
}

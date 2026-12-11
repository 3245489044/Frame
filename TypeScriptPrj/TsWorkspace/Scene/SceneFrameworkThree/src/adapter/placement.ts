/**
 * 通用落位助手：把对象挂进场景根、登记碰撞、按需收集 GLB，不掺产品目录语义。
 *
 * 位置/朝向等主参保持位置参数签名，便于调用点从产品原样迁移；
 * 缺件文案由调用方注入，框架不内置资产清单路径与构建命令。
 */

import * as THREE from "three";
import type { AssetLibrary } from "./assets.js";
import type { ColliderSink } from "../physics/sink.js";

export interface PlacementContext {
  readonly root: THREE.Group;
  /** GLB 资产库；直放场景必须提供，纯程序化场景可省略（null 仅测试通道）。 */
  readonly assets?: AssetLibrary | null;
  readonly colliders: ColliderSink;
  readonly unitBox: THREE.BoxGeometry;
  /**
   * 资产收集钩子：返回 true 表示“只登记、不实例化”（按需加载的第一遍空跑）。
   * 已加载的资产必须返回 false，随后正常实例化。
   */
  readonly demandAsset?: (id: string, x: number, z: number) => boolean;
  /** `strict`（默认）缺件抛错；`optional` 返回 null，仅供测试/离线通道。 */
  readonly assetMode?: "strict" | "optional";
  /** 缺件报错文案；默认只指名 id 与坐标，调用方可附加自己的修复说明。 */
  readonly missingAssetMessage?: (id: string, x: number, z: number) => string;
}

export interface PlaceSpec {
  readonly mesh: THREE.Object3D;
  readonly collider?: OrientedCollider;
}

/** 世界坐标碰撞盒；`yaw` 描述视觉体绕 `mesh.position` 的 Y 旋转。 */
export interface OrientedCollider {
  readonly center: THREE.Vector3;
  readonly size: THREE.Vector3;
  /**
   * 视觉体绕 mesh 原点的 Y 旋转（弧度）。不给时跟随 `mesh.rotation.y`，
   * `size` 视为旋转前的局部尺寸；确需世界轴向盒时显式传 `yaw: 0`。
   */
  readonly yaw?: number;
}

/**
 * 把"挂在 mesh 原点下、绕 Y 旋转"的局部盒换算成世界 AABB。
 *
 * 只换 X/Z：Y 不受 Y 轴旋转影响。盒子中心相对 mesh 原点的偏移也会一起转，
 * 所以货架这类原点在底面的组也能得到正确的中心，而不是只交换宽深。
 */
export function orientedColliderAabb(
  pivot: THREE.Vector3,
  collider: OrientedCollider,
  yaw: number = collider.yaw ?? 0,
): {
  readonly center: THREE.Vector3;
  readonly size: THREE.Vector3;
} {
  if (yaw === 0) return { center: collider.center, size: collider.size };
  const cos = Math.cos(yaw);
  const sin = Math.sin(yaw);
  const dx = collider.center.x - pivot.x;
  const dz = collider.center.z - pivot.z;
  return {
    center: new THREE.Vector3(
      pivot.x + dx * cos + dz * sin,
      collider.center.y,
      pivot.z - dx * sin + dz * cos,
    ),
    size: new THREE.Vector3(
      Math.abs(cos) * collider.size.x + Math.abs(sin) * collider.size.z,
      collider.size.y,
      Math.abs(sin) * collider.size.x + Math.abs(cos) * collider.size.z,
    ),
  };
}

export interface PlaceAssetOptions {
  readonly collider?: boolean;
  readonly scale?: number;
  readonly y?: number;
  readonly tint?: THREE.ColorRepresentation;
  /** LOD 层级：缺省 high（主件）；medium/low 优先用已加载变体，缺变体回退主件。 */
  readonly lod?: 'high' | 'medium' | 'low';
}

/** 挂树 + 开阴影 + 可选碰撞盒。 */
export function placeProp(ctx: PlacementContext, spec: PlaceSpec): void {
  ctx.root.add(spec.mesh);
  spec.mesh.traverse((o) => {
    if (o instanceof THREE.Mesh) {
      o.castShadow = true;
      o.receiveShadow = true;
    }
  });
  if (spec.collider) {
    // 默认跟随视觉体自身的 yaw：程序化道具几乎都在 group.rotation.y 上转向，
    // 逐个调用点补 yaw 迟早会漏；要世界轴向盒时显式传 `yaw: 0`。
    const aabb = orientedColliderAabb(spec.mesh.position, spec.collider, spec.collider.yaw ?? spec.mesh.rotation.y);
    ctx.colliders.addCenter(aabb.center, aabb.size);
  }
}

/** 用资产库直放一个 GLB；strict 缺件抛错，不回退程序化建模。 */
export function placeAsset(
  ctx: PlacementContext,
  id: string,
  x: number,
  z: number,
  rot = 0,
  options: PlaceAssetOptions = {},
): THREE.Object3D | null {
  if (ctx.demandAsset?.(id, x, z)) return null;
  if (!ctx.assets?.has(id)) {
    if (ctx.assetMode !== "optional") {
      const fallback =
        `[placement] 模型库缺少资产 "${id}"（摆放于 x=${x.toFixed(2)}, z=${z.toFixed(2)}）。`;
      throw new Error(ctx.missingAssetMessage?.(id, x, z) ?? fallback);
    }
    return null;
  }

  const object = ctx.assets.instantiate(id, { tint: options.tint, lod: options.lod });
  object.position.set(x, options.y ?? 0, z);
  object.rotation.y = rot;
  if (options.scale && options.scale !== 1) object.scale.setScalar(options.scale);
  ctx.root.add(object);

  if (options.collider !== false) {
    const matrix = new THREE.Matrix4().compose(object.position, object.quaternion, object.scale);
    const aabb = ctx.assets.footprintAabb(id, matrix);
    ctx.colliders.addCenter(
      {
        x: (aabb.min.x + aabb.max.x) / 2,
        y: (aabb.min.y + aabb.max.y) / 2,
        z: (aabb.min.z + aabb.max.z) / 2,
      },
      {
        x: aabb.max.x - aabb.min.x,
        y: aabb.max.y - aabb.min.y,
        z: aabb.max.z - aabb.min.z,
      },
    );
  }
  return object;
}

/** 向 group 里加一个共享单位盒几何体的部件（缩放代替单独几何体）。 */
export function placePart(
  ctx: PlacementContext,
  group: THREE.Object3D,
  mat: THREE.Material,
  w: number,
  h: number,
  d: number,
  x: number,
  y: number,
  z: number,
  ry = 0,
  rx = 0,
  rz = 0,
): THREE.Mesh {
  const mesh = new THREE.Mesh(ctx.unitBox, mat);
  mesh.scale.set(w, h, d);
  mesh.position.set(x, y, z);
  mesh.rotation.set(rx, ry, rz);
  mesh.castShadow = true;
  mesh.receiveShadow = true;
  group.add(mesh);
  return mesh;
}

/**
 * 可绘制对象审计：回答"剩下的提交到底是谁"。
 *
 * 为什么需要：合批账目只说"压成了多少批"，但稳态 `main` 里总有一截不在批次里。
 * 这一截可能来自角色、痕迹层、程序化散件、透明材质、逐件 Mesh——不分类就只能靠猜。
 * 本函数只读场景图，不合并、不改材质、不动可见性，可以在任意时刻跑，也可以进报告。
 *
 * 口径（与 `isStaticEligible` / `compactAssetInstances` 的排除项对齐，顺序即优先级）：
 * - `hidden`：`visible=false`，本来就不提交；
 * - `instanced`：`InstancedMesh`，一个批 = 一次提交（其 `count` 是实例数）；
 * - `skinned`：蒙皮网格，形状随动画变，不能合；
 * - `multi`：多材质 Mesh，一次 Mesh 提交多次，按材质数记；
 * - `transparent`：透明材质不参与合批（排序会变），逐件提交；
 * - `dynamic`：祖先链带 `dynamic` / `noBatch`，靠身份显隐或动画，不能合；
 * - `other`：Points / Line / Sprite 等非 Mesh 可绘制对象；
 * - `static`：能进批次但还没进的普通 Mesh——这个数字不为 0 就说明资格线漏了东西。
 *
 * `draws` 是"每个可绘制对象一次"的下界估计：只用来定位来源，不是渲染器实测值。
 */

import * as THREE from "three";
import { renderPolicyOf } from "./materialBuilder.js";

export interface RenderableAudit {
  /** 可绘制对象总数（含隐藏）。 */
  readonly objects: number;
  /** 估计提交数：每个可见可绘制对象记 1（多材质按材质数）。 */
  readonly draws: number;
  readonly instanced: number;
  readonly instances: number;
  readonly skinned: number;
  readonly multi: number;
  readonly transparent: number;
  /** 透射档（transmissive，独立透射 pass 的材质）的可见网格计数（读数，不参与合批分类）。 */
  readonly transmissive: number;
  readonly dynamic: number;
  readonly other: number;
  readonly hidden: number;
  /** 能进批次却仍是独立 Mesh 的数量；应为 0，不为 0 就是资格线漏洞。 */
  readonly static: number;
  /** 可见的阴影投影体数量（阴影遍的提交规模上限）。 */
  readonly shadowCasters: number;
}

function isDynamic(object: THREE.Object3D): boolean {
  let node: THREE.Object3D | null = object;
  while (node) {
    if (node.userData?.dynamic === true || node.userData?.noBatch === true) return true;
    node = node.parent;
  }
  return false;
}

function materialCount(material: THREE.Material | THREE.Material[]): number {
  return Array.isArray(material) ? material.length : 1;
}

function isTransparent(material: THREE.Material | THREE.Material[]): boolean {
  return Array.isArray(material)
    ? material.some((entry) => renderPolicyOf(entry).transparent)
    : renderPolicyOf(material).transparent;
}

function isTransmissive(material: THREE.Material | THREE.Material[]): boolean {
  return Array.isArray(material)
    ? material.some((entry) => renderPolicyOf(entry).sort === "transmissive")
    : renderPolicyOf(material).sort === "transmissive";
}

export function auditRenderables(root: THREE.Object3D): RenderableAudit {
  let objects = 0;
  let draws = 0;
  let instanced = 0;
  let instances = 0;
  let skinned = 0;
  let multi = 0;
  let transparent = 0;
  let transmissive = 0;
  let dynamic = 0;
  let other = 0;
  let hidden = 0;
  let statics = 0;
  let shadowCasters = 0;

  root.traverse((object) => {
    const renderable =
      (object as THREE.Mesh).isMesh ||
      (object as THREE.Points).isPoints ||
      (object as THREE.Line).isLine ||
      (object as THREE.Sprite).isSprite;
    if (!renderable) return;

    objects += 1;
    if (object.visible === false) {
      hidden += 1;
      return;
    }
    if (object.castShadow) shadowCasters += 1;
    const anyMaterial = (object as THREE.Mesh).material as THREE.Material | THREE.Material[] | undefined;
    if (anyMaterial && isTransmissive(anyMaterial)) transmissive += 1;

    const instancedMesh = object as THREE.InstancedMesh;
    if (instancedMesh.isInstancedMesh) {
      instanced += 1;
      instances += instancedMesh.count;
      draws += 1;
      return;
    }

    const mesh = object as THREE.Mesh;
    if (!mesh.isMesh) {
      other += 1;
      draws += 1;
      return;
    }
    if ((mesh as THREE.SkinnedMesh).isSkinnedMesh) {
      skinned += 1;
      draws += materialCount(mesh.material);
      return;
    }
    if (Array.isArray(mesh.material)) {
      multi += 1;
      draws += mesh.material.length;
      return;
    }
    if (isTransparent(mesh.material)) {
      transparent += 1;
      draws += 1;
      return;
    }
    if (isDynamic(mesh)) {
      dynamic += 1;
      draws += 1;
      return;
    }
    statics += 1;
    draws += 1;
  });

  return {
    objects,
    draws,
    instanced,
    instances,
    skinned,
    multi,
    transparent,
    transmissive,
    dynamic,
    other,
    hidden,
    static: statics,
    shadowCasters,
  };
}
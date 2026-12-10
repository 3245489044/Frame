/**
 * 材质归一化：把"参数完全等价、只是不同实例"的材质替换成同一个实例。
 *
 * 为什么是框架级的一步：合批（`batchStaticMeshes`）的最小分组键是 `(几何, 材质)`。
 * 同一个 GLB 在场景里出现 N 次就会产出 N 份参数相同的材质实例，于是同一份几何
 * 在 N 个资产实例之间永远凑不满一个 InstancedMesh——实测本工程 938 个材质实例
 * 只有 142 个不同签名，多余的 796 个把大量本可合批的网格挡在批次之外。
 *
 * 无损前提（保守到什么程度）：只有当"替换后必然渲染出同样的像素"时才归一化——
 * - 只碰不透明、`opacity === 1`、`alphaTest === 0` 的材质（排序与混合路径不变）；
 * - 默认只碰非自发光材质（自发光/灯罩常有运行期闪烁或开关，共享实例会让它们连坐）；
 * - 只碰没有覆写 `onBeforeCompile / onBeforeRender / customProgramCacheKey` 的材质
 *   （覆写意味着"这一个材质"的着色被代码特殊处理过）；
 * - 只碰静止网格（复用 `isStaticEligible`：排除动态子树、蒙皮、实例化、变形目标、多材质）；
 * - 材质自身的 `defines`、贴图对象（按 uuid）、贴图变换、`userData` 里的纯数据字段
 *   全部进入签名，逐字段相等才算等价。
 *
 * 之所以敢替换而不是"克隆一份共享副本"：签名相等意味着 shader 的所有输入相同，
 * 唯一变化的是 JS 对象身份。运行期若还有代码按对象身份改材质（改颜色、改透明度），
 * 就会串台——这类材质必须显式打 `userData.mutable = true` 或 `userData.canonical = false`
 * 退出归一化。
 */

import * as THREE from "three";
import { signatureOf, type MaterialSignatureInput } from "scene-framework";
import { isStaticEligible } from "./batchMeshes.js";

export interface MaterialCanonOptions {
  /** 业务侧额外资格线；返回 false 的网格不参与归一化。 */
  readonly eligible?: (mesh: THREE.Mesh, root: THREE.Object3D) => boolean;
  /** 允许归一化自发光材质（默认 false：灯罩/指示灯常被运行期改亮度）。 */
  readonly allowEmissive?: boolean;
  /** 允许归一化半透明材质（默认 false：排序与混合次序不能被共享实例改写）。 */
  readonly allowTransparent?: boolean;
}

export interface MaterialCanonStats {
  /** 参与评估的网格数。 */
  readonly scanned: number;
  /** 通过资格线、真正算了签名的网格数。 */
  readonly candidates: number;
  /** 被换成共享实例的网格数。 */
  readonly merged: number;
  /** 归一化后剩下的不同材质数（等于签名数）。 */
  readonly groups: number;
  /** 因资格线被排除的网格数。 */
  readonly skipped: number;
}

const NO_CANON = "canonical";
const MUTABLE = "mutable";

const TEXTURE_SLOTS = [
  "map",
  "normalMap",
  "roughnessMap",
  "metalnessMap",
  "aoMap",
  "emissiveMap",
  "alphaMap",
  "bumpMap",
  "displacementMap",
  "lightMap",
  "envMap",
] as const;

type AnyMaterial = THREE.Material & {
  color?: THREE.Color;
  emissive?: THREE.Color;
  emissiveIntensity?: number;
  roughness?: number;
  metalness?: number;
  alphaTest?: number;
  alphaHash?: boolean;
  vertexColors?: boolean;
  flatShading?: boolean;
  defines?: Record<string, unknown>;
  [key: string]: unknown;
};

/** 浅层稳定序列化：只吃原始值/数组/对象，遇到函数或循环会整体降级为 `-`（保守：拿不到就视为不可比）。 */
function stableExtra(value: unknown): string {
  try {
    const seen = new WeakSet<object>();
    const walk = (node: unknown): unknown => {
      if (node === null || typeof node !== "object") {
        if (typeof node === "function") throw new Error("fn");
        return node ?? "-";
      }
      if (seen.has(node as object)) throw new Error("cycle");
      seen.add(node as object);
      if (Array.isArray(node)) return node.map(walk);
      const out: Record<string, unknown> = {};
      for (const key of Object.keys(node as Record<string, unknown>).sort()) {
        out[key] = walk((node as Record<string, unknown>)[key]);
      }
      return out;
    };
    return JSON.stringify(walk(value));
  } catch {
    return "-";
  }
}

function textureSlotKey(material: AnyMaterial): string {
  const slots: string[] = [];
  for (const slot of TEXTURE_SLOTS) {
    const texture = material[slot] as THREE.Texture | undefined;
    if (!texture) continue;
    // 贴图本身的 uuid + 变换矩阵：换图或改 offset/repeat/rotation 都会改 uv，必须算差异。
    texture.updateMatrix();
    const matrix = texture.matrix;
    slots.push(`${slot}=${texture.uuid}@${[...matrix.elements.map((v) => v.toFixed(6))].join(",")}`);
  }
  return slots.join(";");
}

function definesKey(material: AnyMaterial): string {
  const defines = material.defines as Record<string, unknown> | undefined;
  if (!defines) return "";
  return Object.keys(defines)
    .sort()
    .map((key) => `${key}=${String(defines[key])}`)
    .join(",");
}

function signatureInput(material: AnyMaterial): MaterialSignatureInput {
  return {
    type: material.type,
    color: material.color ? `#${material.color.getHexString()}` : undefined,
    emissive: material.emissive ? `#${material.emissive.getHexString()}` : undefined,
    emissiveIntensity: material.emissiveIntensity,
    roughness: material.roughness,
    metalness: material.metalness,
    opacity: material.opacity,
    transparent: material.transparent,
    alphaTest: material.alphaTest,
    alphaHash: material.alphaHash,
    side: material.side,
    depthWrite: material.depthWrite,
    depthTest: material.depthTest,
    blending: material.blending,
    vertexColors: material.vertexColors,
    flatShading: material.flatShading,
    fog: (material as { fog?: boolean }).fog,
    toneMapped: (material as { toneMapped?: boolean }).toneMapped,
    textures: Object.fromEntries(
      TEXTURE_SLOTS.filter((slot) => material[slot])
        .map((slot) => [slot, (material[slot] as THREE.Texture).uuid]),
    ),
    defines: definesKey(material),
    extra: textureSlotKey(material) + "||" + stableExtra(material.userData ?? {}),
  };
}

/** 默认资格线：在"能合批"的基础上，再加"共享实例不会串台"的约束。 */
function defaultEligible(
  mesh: THREE.Mesh,
  root: THREE.Object3D,
  options: MaterialCanonOptions,
): boolean {
  if (!isStaticEligible(mesh)) return false;
  const material = mesh.material as AnyMaterial;
  if (!material || Array.isArray(mesh.material)) return false;
  if (material.userData?.[NO_CANON] === false || material.userData?.[MUTABLE] === true) return false;
  if (mesh.userData?.[NO_CANON] === false || mesh.userData?.[MUTABLE] === true) return false;
  if (material.onBeforeCompile !== THREE.Material.prototype.onBeforeCompile) return false;
  if (material.onBeforeRender !== THREE.Material.prototype.onBeforeRender) return false;
  const cacheKey = material.customProgramCacheKey;
  if (typeof cacheKey === "function" && cacheKey !== THREE.Material.prototype.customProgramCacheKey) {
    return false;
  }
  if (!options.allowTransparent) {
    if (material.transparent || (material.opacity ?? 1) < 1 || (material.alphaTest ?? 0) > 0) return false;
  }
  if (!options.allowEmissive) {
    const emissive = material.emissive;
    if (emissive && emissive.getHex() !== 0) return false;
    if ((material.emissiveIntensity ?? 0) > 0 && emissive && emissive.getHex() !== 0) return false;
  }
  // 业务侧额外判定。
  void root;
  return true;
}

/**
 * 把 `root` 下静态网格的等价材质归一化成同一个实例。
 *
 * 返回的 `groups` 就是"归一化后还剩多少种着色"，可以直接和合批后的批次数对照：
 * 批次数不可能小于 groups（一个批次至少一个材质）。
 */
export function canonicalizeStaticMaterials(
  root: THREE.Object3D,
  options: MaterialCanonOptions = {},
): MaterialCanonStats {
  const eligible = options.eligible
    ? (mesh: THREE.Mesh, r: THREE.Object3D) =>
        defaultEligible(mesh, r, options) && options.eligible!(mesh, r)
    : (mesh: THREE.Mesh, r: THREE.Object3D) => defaultEligible(mesh, r, options);

  let scanned = 0;
  let candidates = 0;
  let merged = 0;
  const bySignature = new Map<string, THREE.Material>();
  const meshes: THREE.Mesh[] = [];

  root.traverse((object) => {
    if (object === root) return;
    const mesh = object as THREE.Mesh;
    if (!mesh.isMesh) return;
    scanned += 1;
    if (!eligible(mesh, root)) return;
    candidates += 1;
    meshes.push(mesh);
  });

  for (const mesh of meshes) {
    const material = mesh.material as AnyMaterial;
    const signature = signatureOf(signatureInput(material));
    const canonical = bySignature.get(signature);
    if (!canonical) {
      bySignature.set(signature, material);
      continue;
    }
    if (canonical === material) continue;
    mesh.material = canonical;
    merged += 1;
  }

  return {
    scanned,
    candidates,
    merged,
    groups: bySignature.size,
    skipped: scanned - candidates,
  };
}

/**
 * 通用几何后处理链（L3）。
 *
 * 为什么要单独一层
 * ----------------
 * `bakeSweep` / `bakeLathe` / `bakeSkullCap` / `bakePanel` 里原本各写了一份**完全相同**的编排：
 *
 *     base → (relief) → warp → surface(ripple/plates/thickness) → 回填 surface 元数据
 *
 * 四个函数抄了四遍，顺序靠注释和复制维系。任何一处顺序被改，只有那条路径变样；
 * 而"顺序"本身就是语义（warp 先于 relief，会让浮雕被一起缩掉），不是可以自由排列的算子集合。
 *
 * 所以这里做两件事：
 * 1. `applyShapePost`：把**固定顺序**的形态后处理收成一个函数，四处共用，顺序只有一份定义；
 * 2. `GeometryPost` / `runPostChain`：给新几何内核留一个**在固定链之后**追加算子的口子
 *    （顶点属性、掩码、分组），同时不让人往固定链中间插队。
 *
 * 与 P0 的验收关系：`applyShapePost` 与迁移前的 `bakeSweep` 逐行同序、同调用条件
 * （`relief.length > 0` / `warp ?` 的三元短路），迁移后 `glbSha256` 必须逐位不变。
 */

import * as THREE from "three";
import { applyRelief, buildReliefFrame, probeRelief, reliefShiftAt } from "./relief.js";
import type { ReliefBump } from "./relief.js";
import { applyWarp } from "./warp.js";
import type { WarpOptions } from "./warp.js";
import { applySurface } from "./surface.js";
import type { DisplacePresetOptions, PlateOptions, RippleOptions } from "./surface.js";

/** 形态后处理的全部输入。缺省项一律表示"这一步不发生"，与迁移前的三元短路同义。 */
export interface ShapePostOptions {
  /** 径向浮雕；必须与 `reliefSpine` 成对给出。 */
  readonly relief?: readonly ReliefBump[];
  /** 浮雕的参数空间基准：**原始**脊线（未经 refine 细分的那条）。 */
  readonly reliefSpine?: readonly (readonly [number, number, number])[];
  readonly warp?: WarpOptions;
  readonly ripple?: RippleOptions;
  readonly displace?: DisplacePresetOptions;
  readonly thickness: number;
  readonly plates?: PlateOptions;
}

/**
 * 固定顺序的形态后处理。顺序不可调，理由写在下方各步注释里。
 *
 * 顺序：relief（皮上起伏）→ warp（粗形）→ surface（位移 + 成壳/分片）
 * - relief 在 warp 之前：warp 改的是半径尺度，先浮雕再缩放会把起伏一起缩掉；
 * - surface 在最后：它要读**位移后**的法线来成壳。
 */
export function applyShapePost(
  base: THREE.BufferGeometry,
  options: ShapePostOptions,
): THREE.BufferGeometry {
  const bumps = options.relief ?? [];
  const relieved =
    bumps.length > 0 && options.reliefSpine !== undefined
      ? applyRelief(base, options.reliefSpine, bumps)
      : base;
  const warped = options.warp ? applyWarp(relieved, options.warp) : relieved;
  const out = applySurface(warped, {
    ripple: options.ripple,
    displace: options.displace,
    thickness: options.thickness,
    plates: options.plates,
  });
  attachSurfaceMeta(out, base, options);
  return out;
}

/**
 * 把基面的参数化查询接口透传到**最终**几何。
 *
 * `applySurface` 会新建 geometry，`userData` 不继承；不透传的话这个接口在最外层就丢了。
 * 语义边界（必须保留，否则调用方会把 sample 当"最终皮面"用）：
 * - `sample(t, φ)` 是**放样基面**：不含 relief 起伏、不含壳厚；
 * - `shellOffset` 是壳厚，要贴在壳外就沿法线再外移这个量；
 * - `reliefAt(t, φ)` 是浮雕位移量（叠加量），不含在这里就无法精确落在浮雕顶上。
 */
function attachSurfaceMeta(
  out: THREE.BufferGeometry,
  base: THREE.BufferGeometry,
  options: ShapePostOptions,
): void {
  const surface = base.userData["surface"] as Record<string, unknown> | undefined;
  if (surface === undefined) return;

  const bumps = options.relief ?? [];
  // 浮雕框架建一次：`reliefAt` 要把基面点投到**原始**脊线上取 (t, θ)。
  // sweep 的 t 是「细分后」弧长归一化，而 relief 求值的 t 是「原始折线」弧长归一化，
  // 分母不同；不投影就会整体偏一段，症状是「浮雕没长在该长的地方」。
  const frame =
    bumps.length > 0 && options.reliefSpine !== undefined
      ? buildReliefFrame(options.reliefSpine)
      : undefined;

  out.userData["surface"] = {
    ...surface,
    shellOffset: options.thickness,
    reliefCount: bumps.length,
    reliefAt: (t: number, phi: number): number => {
      if (frame === undefined) return 0;
      const baseSample = surface["sample"] as (
        t: number,
        phi: number,
      ) => { readonly point: readonly [number, number, number] };
      const probe = probeRelief(frame, baseSample(t, phi).point);
      if (probe === null) return 0;
      return reliefShiftAt(probe.t, probe.angle, bumps);
    },
  };
}

/** 后处理上下文中可被算子读取的只读信息。 */
export interface PostContext {
  /** 该节点的**原始**脊线（浮雕、沿脊查找用）。 */
  readonly spine?: readonly (readonly [number, number, number])[];
  /** 节点在局部坐标系下的材质标识，供需要按材质分支的算子使用。 */
  readonly materialId?: string;
  /** 其余按 kind 自定义的只读字段。 */
  readonly [key: string]: unknown;
}

/**
 * 可插拔后处理算子。**只允许在固定链之后追加**：
 * 顺序语义已经由 `applyShapePost` 锁定，算子之间不应存在"谁先谁后"的自由度。
 */
export interface GeometryPost {
  readonly id: string;
  apply(geometry: THREE.BufferGeometry, context: PostContext): THREE.BufferGeometry;
}

/** 顺序执行追加算子；空链直接返回原几何（不 clone，保持引用语义）。 */
export function runPostChain(
  geometry: THREE.BufferGeometry,
  chain: readonly GeometryPost[],
  context: PostContext = {},
): THREE.BufferGeometry {
  let result = geometry;
  for (const post of chain) result = post.apply(result, context);
  return result;
}

/**
 * 顶点属性写入算子：按回调逐顶点算标量，写成自定义 attribute。
 *
 * 这是拓扑族真正需要、而现有放样族从未具备的能力——显式 quad 网格没有
 * implicit 的 `paint` 分区可用，色彩与掩码必须落到顶点上。
 * 回调拿到的是**最终**坐标（后处理之后），所以它可以依赖壳厚与浮雕。
 */
export function vertexAttributePost(
  id: string,
  attributeName: string,
  itemSize: number,
  evaluate: (
    vertex: THREE.Vector3,
    index: number,
    context: PostContext,
  ) => readonly number[],
): GeometryPost {
  return {
    id,
    apply(geometry, context) {
      const position = geometry.getAttribute("position") as THREE.BufferAttribute | undefined;
      if (!position) return geometry;
      const count = position.count;
      const values = new Float32Array(count * itemSize);
      const vertex = new THREE.Vector3();
      for (let index = 0; index < count; index++) {
        vertex.set(position.getX(index), position.getY(index), position.getZ(index));
        const row = evaluate(vertex, index, context);
        for (let c = 0; c < itemSize; c++) values[index * itemSize + c] = row[c] ?? 0;
      }
      const clone = geometry.clone();
      clone.setAttribute(attributeName, new THREE.BufferAttribute(values, itemSize));
      return clone;
    },
  };
}

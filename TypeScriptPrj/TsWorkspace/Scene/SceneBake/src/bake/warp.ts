/**
 * 通用变形层（profileWarp）：给任何原语一个「沿轴的半径函数」，而不是再加一个新 kind。
 *
 * 起因：下颌收窄、腰收、踝收这三件事此前只能靠「把椭球换成三四个 sweep」来做，
 * 每加一处收腰就多一个构造件，而且一改身高全部错位。真实形体的差别其实只是一条
 * **沿轴的分段线性半径函数**：
 *
 * ```json
 * "warp": { "axis": "y", "f": [[0, 0.62], [0.45, 0.86], [0.8, 1.0], [1, 1.0]],
 *          "tip": { "axis": "z", "at": 0.08, "depth": 0.012, "extent": 0.16 } }
 * ```
 *
 * - `axis`：归一化的方向（0 = 该轴包围盒最小处，1 = 最大处）；
 * - `f`：`[t, k]` 分段线性，k 是**另外两轴**相对轴心的缩放系数；
 * - `tip`：在 `at` 附近沿某轴把截面中心推出去，高斯衰减（`extent` 是半衰宽度），
 *   下巴的尖、鼻梁、胸甲的外凸都是这一个量。
 *
 * 这一层只动顶点，不动拓扑，所以对闭合网格（椭球/壳）与开放网格（发盖/布板）同样成立，
 * 也不会引入退化三角——这是「加自由度不加构造件」的最小代价。
 */

import * as THREE from "three";
import { SceneBakeError } from "../errors.js";

export type WarpAxis = "x" | "y" | "z";

export interface WarpTipOptions {
  /** 推向哪一根轴（世界轴，米）。 */
  readonly axis: WarpAxis;
  /** 推力最大的位置（归一化高度 0..1）。 */
  readonly at: number;
  /** 最大推力（米）；负值向内收。 */
  readonly depth: number;
  /** 高斯半宽（归一化高度，默认 0.15）：0.1 只影响局部，0.3 影响半段。 */
  readonly extent?: number;
}

export interface WarpOptions {
  /** 沿哪根轴归一化。 */
  readonly axis: WarpAxis;
  /** 分段线性半径系数 `[t, k]`，t 必须递增、落在 [0,1]；k > 0。 */
  readonly f?: readonly (readonly [number, number])[];
  readonly tip?: WarpTipOptions;
  /** 多个局部推力（鼻梁 + 下巴 + 眉弓这种同轴多峰）：按权重叠加。 */
  readonly tips?: readonly WarpTipOptions[];
}

const AXIS_INDEX: Readonly<Record<WarpAxis, 0 | 1 | 2>> = { x: 0, y: 1, z: 2 };

/** 分段线性求值：t 落在区间外时取端点值（不外插，避免端点放大成喇叭口）。 */
export function piecewiseLinear(f: readonly (readonly [number, number])[], t: number): number {
  if (f.length === 0) return 1;
  const first = f[0]!;
  if (t <= first[0]) return first[1];
  for (let i = 1; i < f.length; i++) {
    const previous = f[i - 1]!;
    const current = f[i]!;
    if (t <= current[0]) {
      const span = current[0] - previous[0];
      if (span <= 0) return current[1];
      const u = (t - previous[0]) / span;
      return previous[1] + (current[1] - previous[1]) * u;
    }
  }
  return f[f.length - 1]![1];
}

/**
 * 沿轴缩放另外两轴 + 局部推心。返回新几何（不改入参）。
 *
 * 轴心取该轴的 0 值（局部坐标系的轴即模型自身的轴）：角色件的局部原点本来就在
 * 关节/中心线上，绕 0 缩放不会把形体甩到一边。
 */
export function applyWarp(geometry: THREE.BufferGeometry, options: WarpOptions): THREE.BufferGeometry {
  const axial = AXIS_INDEX[options.axis];
  const parallel = ([0, 1, 2] as const).filter((index) => index !== axial);

  const clone = geometry.clone();
  const position = clone.getAttribute("position") as THREE.BufferAttribute;
  if (!position) {
    throw new SceneBakeError("warp/position-missing", "warp 需要 position 属性");
  }
  clone.computeBoundingBox();
  const box = clone.boundingBox;
  if (!box) throw new SceneBakeError("warp/bbox-missing", "warp 无法计算包围盒");
  const min = [box.min.x, box.min.y, box.min.z][axial]!;
  const max = [box.max.x, box.max.y, box.max.z][axial]!;
  const extent = max - min;
  // 单薄片（厚度为 0）在轴向上没有分布：此时 t 恒取 1（顶端系数），不做除零。
  const scaleT = extent > 1e-6 ? 1 / extent : 0;

  const f = options.f ?? [];
  const tips: WarpTipOptions[] = [];
  if (options.tip) tips.push(options.tip);
  for (const extra of options.tips ?? []) tips.push(extra);

  for (let index = 0; index < position.count; index++) {
    const x = position.getX(index);
    const y = position.getY(index);
    const z = position.getZ(index);
    const raw: number[] = [x, y, z];
    const t = Math.min(1, Math.max(0, (raw[axial]! - min) * scaleT));

    if (f.length > 0) {
      const k = piecewiseLinear(f, t);
      if (!(k > 0)) {
        throw new SceneBakeError("warp/scale-invalid", `warp.f 的缩放系数必须为正，t=${t.toFixed(3)} 处为 ${k}`, { t, k });
      }
      for (const index2 of parallel) raw[index2] = raw[index2]! * k;
    }

    for (const tip of tips) {
      const tipAxis = AXIS_INDEX[tip.axis];
      const tipExtent = Math.max(1e-4, tip.extent ?? 0.15);
      const u = (t - tip.at) / tipExtent;
      const weight = Math.exp(-u * u);
      // 只推「该轴的正面那一半」：鼻梁/下巴是前方凸起，不该把后脑也一起前移。
      const low = [box.min.x, box.min.y, box.min.z][tipAxis]!;
      const high = [box.max.x, box.max.y, box.max.z][tipAxis]!;
      const half = Math.max(1e-6, (high - low) * 0.5);
      const side = Math.min(1, Math.max(0, (raw[tipAxis] ?? 0) / half));
      // 侧向权重用 smoothstep，避免在轴心处留下一条折痕。
      const lateral = side * side * (3 - 2 * side);
      raw[tipAxis] = (raw[tipAxis] ?? 0) + tip.depth * weight * lateral;
    }

    position.setXYZ(index, raw[0] ?? x, raw[1] ?? y, raw[2] ?? z);
  }
  position.needsUpdate = true;

  // 半径函数与推心都会改变曲率：解析法线失效，重算并把接缝按索引平滑。
  clone.computeVertexNormals();
  clone.computeBoundingBox();
  clone.computeBoundingSphere();
  return clone;
}

export interface PleatsOptions {
  /** 一圈几道褶（沿 uv.x 的周期数）。 */
  readonly count: number;
  /** 褶深（米）：半径的正弦峰谷半幅。 */
  readonly depth: number;
}

/**
 * 褶（`pleats`）：按 uv.x 在**截面半径**上加减正弦，产出的是一圈起伏的真截面。
 *
 * 与 `ripple` 的区别在几何层：`ripple` 沿顶点法线位移，法线在成壳/接缝上会被打断，
 * 于是同一组参数在不同件上读成不同东西；`pleats` 只改半径，对回转体与布板都成立，
 * 而且改的是**轮廓**——前视图上直接可见。
 *
 * 轴默认局部 Y（所有回转件与布板都以 Y 为轴）：取另两轴的径向长度，加减之后按比例
 * 缩放这两个分量，所以不改变高度，也不动上下缘的站数。
 */
export function applyPleats(
  geometry: THREE.BufferGeometry,
  options: PleatsOptions,
  axis: WarpAxis = "y",
): THREE.BufferGeometry {
  if (!(options.depth > 0) || !(options.count >= 1)) return geometry;
  const uv = geometry.getAttribute("uv");
  if (!uv) {
    throw new SceneBakeError("pleats/uv-missing", "pleats 需要 uv 属性（U 取自 uv.x）");
  }
  const axial = AXIS_INDEX[axis];
  const radial: readonly [0 | 1 | 2, 0 | 1 | 2] = axial === 0 ? [1, 2] : axial === 1 ? [0, 2] : [0, 1];

  const clone = geometry.clone();
  const position = clone.getAttribute("position") as THREE.BufferAttribute;
  const uvAttr = clone.getAttribute("uv") as THREE.BufferAttribute;

  for (let index = 0; index < position.count; index++) {
    const pa = position.getComponent(index, radial[0]);
    const pb = position.getComponent(index, radial[1]);
    const radius = Math.hypot(pa, pb);
    if (!(radius > 1e-6)) continue;
    const u = uvAttr.getX(index);
    const scaled = radius + options.depth * Math.cos(Math.PI * 2 * options.count * u);
    if (!(scaled > 1e-6)) continue;
    const ratio = scaled / radius;
    position.setComponent(index, radial[0], pa * ratio);
    position.setComponent(index, radial[1], pb * ratio);
  }
  position.needsUpdate = true;
  clone.computeVertexNormals();
  clone.computeBoundingBox();
  clone.computeBoundingSphere();
  return clone;
}

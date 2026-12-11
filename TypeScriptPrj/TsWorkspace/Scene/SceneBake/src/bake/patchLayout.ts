/**
 * 面片布局内核：**命名边界曲线 + Coons 面片**，片与片共享曲线顶点。
 *
 * 为什么需要它
 * ------------
 * 前两个内核都还受「规则栅格」约束：
 * - 放样族（sweep/lathe）的顶点落在「第 i 站 × 第 j 列」上，没有孔；
 * - 开窗（shellHoles）能在栅格上挖洞，但洞缘只能是横竖折线（阶梯）——
 *   因为顶点只能落在整数下标上，quad 网格表达不了一条斜边。
 *
 * 于是眼眶边缘永远是一圈扇贝。这不是参数没调好，是**坐标被格子锁住**。
 *
 * 面片布局换掉这个前提：拓扑由**边界曲线**决定，不由格子决定。
 * 每条曲线是一串自由点位（按弧长等分），片内用 Coons 插值填面。
 * 曲线多密，边界就有多光滑；片与片引用同一条曲线，共边是**同一个顶点索引**，
 * 所以零缝这件事不依赖容差，也不依赖「别碰巧差太多」。
 *
 * 与 paysheet / 环带的分工
 * - 面片（本文件）：脸的「皮」，任意四边区域，可拼出额头、颊、鼻梁、口周；
 * - 环带（`topology.ts`）：带孔的区域（眼周：外缘曲线 → 眼裂曲线）；
 * - 放样（`sweep.ts`）：整段回转体（头壳、肢体），保留，不废弃。
 *
 * 坐标口径：节点局部坐标（米）。
 */

import * as THREE from "three";
import {
  sampleCoonsGrid,
  gridNormal,
  type BoundaryCurve,
  type CoonsPatchSpec,
  type EdgeRef,
  type Point3,
} from "./coons.js";

export interface PatchLayoutSpec {
  readonly curves: readonly BoundaryCurve[];
  /** 四边面片：任意四边区域（额头、颊、鼻梁、口周）。 */
  readonly patches?: readonly CoonsPatchSpec[];
  /** 环带：两条闭环曲线之间铺同心环，内环即孔（眼周、口裂、鼻孔）。 */
  readonly bands?: readonly PathBandSpec[];
}

/**
 * 环带：`outer` 曲线到 `inner` 曲线的同心网格，点数必须相等（闭环）。
 *
 * 它和 `topology.ts` 的 `LoopBandSpec` 是同一件事，区别在于**环来自本文件的曲线表**：
 * 眼周那块皮的外缘曲线，同时也是相邻 Coons 片的边界曲线，两者共索引——
 * 这才是「整张脸拼得起来」的那一步。`topology.ts` 继续保留，用于独立成型的小件。
 */
export interface PathBandSpec {
  readonly id: string;
  readonly outer: string;
  readonly inner: string;
  readonly rings?: number;
  /**
   * 沿「外→内」的深度剖面（米）。u=0 外环、u=1 内环。
   *
   * 三种写法等价：函数、单个数字（整圈等深）、二元组 `[起点, 峰值]`（按半正弦推进，末端导数为 0）。
   * 二元组和 `shellHoles` 的开窗口径一致，目的是让人不用手写曲线就能得到「碗」。
   */
  readonly depth?: number | readonly [number, number] | ((u: number) => number);
  /** 作用方向；缺省用两环平均法线。 */
  readonly normal?: Point3;
}

export interface PatchLayoutResult {
  readonly geometry: THREE.BufferGeometry;
  /** 曲线 id → 顶点索引（按曲线自身顺序）。表情驱动、眼睑开合、后续接环带都读这个。 */
  readonly curves: ReadonlyMap<string, readonly number[]>;
  readonly stats: {
    readonly vertexCount: number;
    readonly triangleCount: number;
    readonly quadCount: number;
    /** 只属一个三角形的边数。= 所有片未共享的边界长度之和。 */
    readonly boundaryEdges: number;
    /** 被三个及以上三角形共享的边数。必须为 0（共享边是被两个片各用一次，属正常）。 */
    readonly nonManifoldEdges: number;
    readonly patchCount: number;
    readonly bandCount: number;
    /** 被 ≥2 张片共用的曲线条数——这就是「片间零缝」的直接证据。 */
    readonly sharedCurves: number;
  };
}

/**
 * 顶点去重网格：1 µm。
 *
 * 必需，不是为了省顶点。两条曲线各自采样时，共享的那个角点会算出两个**数值相同但
 * 索引不同**的顶点，平滑着色下那条接缝的法线各自平均，肉眼是一条亮线。
 * 按位置合并后，共享边上从头到尾都是同一个索引序列，接缝在拓扑层面就不存在。
 */
const WELD = 1e-6;

function weldKey(p: Point3): string {
  return `${Math.round(p[0] / WELD)}_${Math.round(p[1] / WELD)}_${Math.round(p[2] / WELD)}`;
}

/** band 的深度剖面归一化：数字 / 二元组 / 函数 → 函数。 */
function bandDepthProfile(
  depth: number | readonly [number, number] | ((u: number) => number) | undefined,
): (u: number) => number {
  if (depth === undefined) return () => 0;
  if (typeof depth === "number") return () => depth;
  if (Array.isArray(depth)) {
    const [start, peak] = depth as readonly [number, number];
    // smoothstep：两端导数都为 0。用半正弦（sin πu/2）时 u=0 处斜率最大，
    // 环带一落到脸面上就立刻往下折，外缘会显出一圈凸台状的硬边。
    return (u: number) => start + (peak - start) * (u * u * (3 - 2 * u));
  }
  return depth as (u: number) => number;
}

/** 闭环的平均法线（Newell 法，对非平面环稳定）。 */function newellNormal(points: readonly Point3[]): THREE.Vector3 {
  const n = new THREE.Vector3();
  const count = points.length;
  for (let i = 0; i < count; i++) {
    const a = points[i]!;
    const b = points[(i + 1) % count]!;
    n.x += (a[1] - b[1]) * (a[2] + b[2]);
    n.y += (a[2] - b[2]) * (a[0] + b[0]);
    n.z += (a[0] - b[0]) * (a[1] + b[1]);
  }
  return n.lengthSq() < 1e-20 ? new THREE.Vector3(0, 0, 1) : n.normalize();
}

export function buildPatchLayout(spec: PatchLayoutSpec): PatchLayoutResult {
  const curveById = new Map<string, BoundaryCurve>();
  for (const curve of spec.curves) {
    if (curveById.has(curve.id)) throw new Error(`patchLayout: 曲线 id 重复 "${curve.id}"`);
    if (curve.points.length < 2) throw new Error(`patchLayout: 曲线 "${curve.id}" 至少需要 2 个点`);
    curveById.set(curve.id, curve);
  }

  const positions: number[] = [];
  const uvs: number[] = [];
  const indices: number[] = [];
  const weld = new Map<string, number>();

  /** 取或建一个顶点（按位置去重）。返回顶点索引。 */
  const vertexAt = (p: Point3): number => {
    const key = weldKey(p);
    const hit = weld.get(key);
    if (hit !== undefined) return hit;
    const index = positions.length / 3;
    positions.push(p[0], p[1], p[2]);
    weld.set(key, index);
    return index;
  };

  const curveIndex = new Map<string, { index: number[]; points: Point3[] }>();
  /**
   * 取一条曲线（或它的一段）的顶点索引。
   *
   * `range` 是关键：闭环曲线（眼眶外缘、眼裂、口裂）必须能被切成若干段，分别交给
   * 相邻的 Coons 片当边界。不给 range 就只能整条用，闭环永远接不上开放片。
   * 索引按位置去重，所以同一段被多处引用时拿到的仍是同一批顶点。
   */
  const ensureCurve = (ref: EdgeRef): { index: number[]; points: readonly Point3[] } => {
    const curve = curveById.get(ref.curve);
    if (!curve) throw new Error(`patchLayout: 片引用了不存在的曲线 "${ref.curve}"`);
    const range = ref.range;
    const key = range ? `${ref.curve}@${range[0]}-${range[1]}` : ref.curve;
    let slot = curveIndex.get(key);
    if (!slot) {
      let points: Point3[];
      if (!range) {
        points = curve.points.map((p) => [p[0], p[1], p[2]] as Point3);
      } else {
        const total = curve.points.length;
        const [rawStart, rawEnd] = range;
        if (!Number.isInteger(rawStart) || !Number.isInteger(rawEnd)) {
          throw new Error(`patchLayout: 曲线 "${ref.curve}" 的 range 必须是整数索引`);
        }
        if (rawStart < 0 || rawStart >= total) {
          throw new Error(`patchLayout: 曲线 "${ref.curve}" 的 range 起点 ${rawStart} 越界（共 ${total} 点）`);
        }
        points = [];
        if (curve.closed === true) {
          // 闭环按模回绕走，允许跨过首尾。
          const span = ((rawEnd - rawStart) % total + total) % total;
          if (span === 0) {
            throw new Error(`patchLayout: 曲线 "${ref.curve}" 是闭环，range 的起止不能相同`);
          }
          for (let k = 0; k <= span; k++) {
            const p = curve.points[(rawStart + k) % total]!;
            points.push([p[0], p[1], p[2]]);
          }
        } else {
          if (rawEnd < rawStart || rawEnd >= total) {
            throw new Error(
              `patchLayout: 曲线 "${ref.curve}" 是开放曲线，range 必须单调且在 0..${total - 1} 内`,
            );
          }
          for (let k = rawStart; k <= rawEnd; k++) {
            const p = curve.points[k]!;
            points.push([p[0], p[1], p[2]]);
          }
        }
      }
      const index = points.map((p) => vertexAt(p));
      slot = { index, points };
      curveIndex.set(key, slot);
    }
    if (!ref.reversed) return { index: slot.index, points: slot.points };
    // 反向只翻索引与点序，绝不新建顶点——否则共享边的去重就白做了。
    return { index: [...slot.index].reverse(), points: [...slot.points].reverse() };
  };

  let quadCount = 0;
  let bandCount = 0;
  const curveUseCount = new Map<string, number>();
  const bumpUse = (id: string): void => {
    curveUseCount.set(id, (curveUseCount.get(id) ?? 0) + 1);
  };

  if ((spec.patches ?? []).length === 0 && (spec.bands ?? []).length === 0) {
    throw new Error("patchLayout: patches 与 bands 不能同时为空");
  }

  for (const patch of spec.patches ?? []) {
    const c0 = ensureCurve(patch.c0);
    const c1 = ensureCurve(patch.c1);
    const d0 = ensureCurve(patch.d0);
    const d1 = ensureCurve(patch.d1);
    bumpUse(patch.c0.curve);
    bumpUse(patch.c1.curve);
    bumpUse(patch.d0.curve);
    bumpUse(patch.d1.curve);

    const nu = c0.points.length - 1;
    const nv = d0.points.length - 1;
    if (c1.points.length !== nu + 1) {
      throw new Error(
        `patchLayout: 片 "${patch.id}" 的 c0(${nu + 1}) 与 c1(${c1.points.length}) 点数不等`,
      );
    }
    if (d1.points.length !== nv + 1) {
      throw new Error(
        `patchLayout: 片 "${patch.id}" 的 d0(${nv + 1}) 与 d1(${d1.points.length}) 点数不等`,
      );
    }

    // Coons 只用来算**内部点**：四个边界方向上的点全部走曲线顶点表，
    // 这样边界与邻片共索引，数学上不存在缝隙。
    const grid = sampleCoonsGrid({ c0: c0.points, c1: c1.points, d0: d0.points, d1: d1.points });
    const normal = patch.normal
      ? new THREE.Vector3(...patch.normal).normalize()
      : gridNormal(grid, nu, nv);
    const depth = patch.depth;

    const cell: number[][] = [];
    for (let j = 0; j <= nv; j++) {
      const row: number[] = [];
      for (let i = 0; i <= nu; i++) {
        const u = i / nu;
        const v = j / nv;
        if (j === 0) {
          row.push(c0.index[i]!);
          continue;
        }
        if (j === nv) {
          row.push(c1.index[i]!);
          continue;
        }
        if (i === 0) {
          row.push(d0.index[j]!);
          continue;
        }
        if (i === nu) {
          row.push(d1.index[j]!);
          continue;
        }
        const p = grid[j * (nu + 1) + i]!;
        const shift = depth ? depth(u, v) : 0;
        const placed: Point3 = [
          p[0] + normal.x * shift,
          p[1] + normal.y * shift,
          p[2] + normal.z * shift,
        ];
        row.push(vertexAt(placed));
      }
      cell.push(row);
    }

    for (let j = 0; j < nv; j++) {
      for (let i = 0; i < nu; i++) {
        const a = cell[j]![i]!;
        const b = cell[j]![i + 1]!;
        const c = cell[j + 1]![i + 1]!;
        const d = cell[j + 1]![i]!;
        indices.push(a, b, c, a, c, d);
        quadCount += 1;
      }
    }
  }

  for (const band of spec.bands ?? []) {
    const outerCurve = curveById.get(band.outer);
    const innerCurve = curveById.get(band.inner);
    if (!outerCurve) throw new Error(`patchLayout: band "${band.id}" 引用了不存在的曲线 "${band.outer}"`);
    if (!innerCurve) throw new Error(`patchLayout: band "${band.id}" 引用了不存在的曲线 "${band.inner}"`);
    bumpUse(band.outer);
    bumpUse(band.inner);
    const outer = ensureCurve({ curve: band.outer });
    const count = outer.points.length;
    const innerPoints = innerCurve.points;
    if (innerPoints.length !== count) {
      throw new Error(
        `patchLayout: band "${band.id}" 的 outer(${count}) 与 inner(${innerPoints.length}) 点数不等；` +
          "两条闭环必须逐点对齐（同一条边界上再细分，否则同心环会扭）",
      );
    }
    const rings = Math.max(1, Math.min(Math.round(band.rings ?? 3), 32));
    const profile = bandDepthProfile(band.depth);
    const normal = band.normal
      ? new THREE.Vector3(...band.normal).normalize()
      : newellNormal(outer.points).add(newellNormal(innerPoints)).normalize();
    const useNormal = normal.lengthSq() < 1e-12 ? new THREE.Vector3(0, 0, 1) : normal;

    const layers: number[][] = [outer.index];
    for (let k = 1; k < rings; k++) {
      const u = k / rings;
      const shift = profile(u);
      const row: number[] = [];
      for (let i = 0; i < count; i++) {
        const a = outer.points[i]!;
        const b = innerPoints[i]!;
        const placed: Point3 = [
          a[0] + (b[0] - a[0]) * u + useNormal.x * shift,
          a[1] + (b[1] - a[1]) * u + useNormal.y * shift,
          a[2] + (b[2] - a[2]) * u + useNormal.z * shift,
        ];
        row.push(vertexAt(placed));
      }
      layers.push(row);
    }

    // 内环：depth 收到 0 时走 ensureCurve 复用曲线索引（这样它能被别的片共享）；
    // depth 不为 0 时按同一剖面推出内环——**不推就永远是个平底环**，
    // 「碗」全靠中间层插值出不来，最里面那圈会顶在壳面上形成一个凸台。
    // 注意这里不能先 ensureCurve(inner) 再丢点：那会注册一圈没人用的顶点（孤立点，必被门禁拒）。
    const innerShift = profile(1);
    if (Math.abs(innerShift) < 1e-9) {
      layers.push(ensureCurve({ curve: band.inner }).index);
    } else {
      const row: number[] = [];
      for (let i = 0; i < count; i++) {
        const b = innerPoints[i]!;
        row.push(
          vertexAt([
            b[0] + useNormal.x * innerShift,
            b[1] + useNormal.y * innerShift,
            b[2] + useNormal.z * innerShift,
          ]),
        );
      }
      layers.push(row);
    }

    for (let k = 0; k < rings; k++) {
      const A = layers[k]!;
      const B = layers[k + 1]!;
      for (let i = 0; i < count; i++) {
        const i2 = (i + 1) % count;
        indices.push(A[i]!, A[i2]!, B[i]!, A[i2]!, B[i2]!, B[i]!);
        quadCount += 1;
      }
    }
    bandCount += 1;
  }

  const geometry = new THREE.BufferGeometry();
  geometry.setAttribute("position", new THREE.Float32BufferAttribute(positions, 3));
  // uv 用**沿 −z 的平面投影**（包围盒归一），不用「片内 (u,v)」。
  // 原因：片间共享的顶点只有一份 uv，两片各按自己的参数化写一次，第二次覆盖第一次，
  // 共享边那一排三角形的 UV 面积就被压成 0（门禁 `check/uv-degenerate` 直接拒）。
  // 平面投影天然唯一、连续、不退化；无贴图的管线只需要 TEXCOORD_0 存在且合法。
  {
    const count = positions.length / 3;
    let minX = Infinity;
    let maxX = -Infinity;
    let minY = Infinity;
    let maxY = -Infinity;
    for (let i = 0; i < count; i++) {
      const x = positions[i * 3]!;
      const y = positions[i * 3 + 1]!;
      if (x < minX) minX = x;
      if (x > maxX) maxX = x;
      if (y < minY) minY = y;
      if (y > maxY) maxY = y;
    }
    const sx = maxX - minX || 1;
    const sy = maxY - minY || 1;
    for (let i = 0; i < count; i++) {
      uvs.push((positions[i * 3]! - minX) / sx, (positions[i * 3 + 1]! - minY) / sy);
    }
  }
  geometry.setAttribute("uv", new THREE.Float32BufferAttribute(uvs, 2));
  geometry.setIndex(indices);
  geometry.computeVertexNormals();

  const edgeCount = new Map<string, number>();
  for (let t = 0; t < indices.length; t += 3) {
    const tri = [indices[t]!, indices[t + 1]!, indices[t + 2]!];
    for (let e = 0; e < 3; e++) {
      const a = tri[e]!;
      const b = tri[(e + 1) % 3]!;
      const key = a < b ? `${a}_${b}` : `${b}_${a}`;
      edgeCount.set(key, (edgeCount.get(key) ?? 0) + 1);
    }
  }
  let boundaryEdges = 0;
  let nonManifoldEdges = 0;
  for (const uses of edgeCount.values()) {
    if (uses === 1) boundaryEdges += 1;
    else if (uses > 2) nonManifoldEdges += 1;
  }

  let sharedCurves = 0;
  for (const count of curveUseCount.values()) if (count >= 2) sharedCurves += 1;

  const curveOut = new Map<string, readonly number[]>();
  for (const [id, slot] of curveIndex) curveOut.set(id, slot.index);

  return {
    geometry,
    curves: curveOut,
    stats: {
      vertexCount: positions.length / 3,
      triangleCount: indices.length / 3,
      quadCount,
      boundaryEdges,
      nonManifoldEdges,
      patchCount: (spec.patches ?? []).length,
      bandCount,
      sharedCurves,
    },
  };
}

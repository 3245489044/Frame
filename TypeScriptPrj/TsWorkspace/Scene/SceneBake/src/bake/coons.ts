/**
 * Coons 面片：**四条边界曲线 → 一张 quad 网格**。
 *
 * 为什么需要它
 * ------------
 * 放样族（sweep/lathe）和开窗（shellHoles）的网格都长在**规则栅格**上：
 * 顶点只能落在整数下标上，于是任何「洞」的边界必然是横竖折线（阶梯）。
 * 想把眼眶边缘做成一条真曲线，就必须让边界顶点可以自由落位——
 * 那就不能再从栅格出发，而要从**边界曲线**出发。
 *
 * Coons 是这一步的最小数学：给定四条边界，插值出中间面。
 * 它的性质正好是我们需要的：
 * 1. 边界直接穿过输入曲线（片与片共享一条曲线 → 网格天然共边，零缝）；
 * 2. 内部是规则 (nu × nv) quad，没有三角形，边缘不会出现斜切；
 * 3. 边界可以是任意采样密度，**曲线多密边界就多光滑**，不受任何「环向段数」约束。
 *
 * 公式（双线性 Coons，transfinite 插值）：
 *
 *   S(u,v) = (1−v)·C₀(u) + v·C₁(u) + (1−u)·D₀(v) + u·D₁(v)
 *          − [ (1−u)(1−v)P₀₀ + u(1−v)P₁₀ + (1−u)v·P₀₁ + u·v·P₁₁ ]
 *
 * 后一项减去的是「四条边界的双线性近似」：不加它时四条边各被算两次，
 * 角点会被推出去一个边界长度——这是 Coons 最典型的错法。
 *
 * 坐标口径：节点局部坐标（米），与其它 kind 一致。
 */

import * as THREE from "three";

export type Point3 = readonly [number, number, number];

/** 一条命名边界曲线。`points` 按自身顺序排列；`closed` 为 true 时首尾相接（末点不重复首点）。 */
export interface BoundaryCurve {
  readonly id: string;
  readonly points: readonly Point3[];
  readonly closed?: boolean;
}

/**
 * 边引用：指向一条曲线、或者它的一段。
 *
 * - `reversed`：按曲线反向读（相邻两片对同一条边的遍历方向相反）。
 * - `range`：`[起, 止]` 顶点下标，**含两端**。闭环曲线按模回绕，可跨过首尾。
 *   没有它，闭环（眼眶外缘、眼裂、口裂）就只能整条用，永远接不上开放的四边片。
 */
export interface EdgeRef {
  readonly curve: string;
  readonly reversed?: boolean;
  readonly range?: readonly [number, number];
}

export interface CoonsPatchSpec {
  readonly id: string;
  /** v=0 那条边（沿 u 走），起点 = (0,0) 角，终点 = (1,0) 角。 */
  readonly c0: EdgeRef;
  /** v=1 那条边（沿 u 走），起点 = (0,1) 角，终点 = (1,1) 角。 */
  readonly c1: EdgeRef;
  /** u=0 那条边（沿 v 走），起点 = (0,0) 角，终点 = (0,1) 角。 */
  readonly d0: EdgeRef;
  /** u=1 那条边（沿 v 走），起点 = (1,0) 角，终点 = (1,1) 角。 */
  readonly d1: EdgeRef;
  /**
   * 沿面片法线的起伏，单位米。u,v ∈ [0,1]。
   * 眼眶凹槽、鼻梁脊都用它——它改的是**片内**形状，不动边界，所以拼接不受影响。
   */
  readonly depth?: (u: number, v: number) => number;
  /** `depth` 的作用方向；缺省用面片平均法线（Newell 法）。 */
  readonly normal?: Point3;
}

/**
 * 按累计弧长在折线上取参数 u∈[0,1] 的点。
 *
 * 用弧长而不是「第几个点」：边界曲线的采样密度往往不均匀（曲率大的地方点更密），
 * 按下标插值会让 Coons 的 u 在曲率大的地方走得慢，片内网格歪向一侧。
 */
export function samplePolylineAt(points: readonly Point3[], u: number, out = new THREE.Vector3()): THREE.Vector3 {
  const n = points.length;
  if (n === 0) throw new Error("coons: 边界曲线没有点");
  if (n === 1) return out.set(points[0]![0], points[0]![1], points[0]![2]);
  const seg: number[] = new Array(n);
  seg[0] = 0;
  let total = 0;
  for (let i = 0; i < n - 1; i++) {
    const a = points[i]!;
    const b = points[i + 1]!;
    total += Math.hypot(b[0] - a[0], b[1] - a[1], b[2] - a[2]);
    seg[i + 1] = total;
  }
  if (total <= 1e-12) return out.set(points[0]![0], points[0]![1], points[0]![2]);
  const target = Math.min(1, Math.max(0, u)) * total;
  let lo = 0;
  let hi = n - 1;
  while (lo < hi - 1) {
    const mid = (lo + hi) >> 1;
    if (seg[mid]! <= target) lo = mid;
    else hi = mid;
  }
  const span = seg[hi]! - seg[lo]! || 1;
  const f = (target - seg[lo]!) / span;
  const a = points[lo]!;
  const b = points[hi]!;
  return out.set(a[0] + (b[0] - a[0]) * f, a[1] + (b[1] - a[1]) * f, a[2] + (b[2] - a[2]) * f);
}

/**
 * 由四条**已对齐点数**的边算出 (nu+1) × (nv+1) 点阵（行优先，v 为行）。
 *
 * 刻意按下标对齐而不是按弧长采样：片的边界顶点必须与邻片**是同一批点**，
 * 否则共享边就会有 1e-9 级的错位，平滑着色下变成一条亮线。
 * 「边上的点是否均匀」由生成端负责（按弧长等分后写进曲线），内核不替它猜。
 */
export function sampleCoonsGrid(options: {
  readonly c0: readonly Point3[];
  readonly c1: readonly Point3[];
  readonly d0: readonly Point3[];
  readonly d1: readonly Point3[];
}): Point3[] {
  const { c0, c1, d0, d1 } = options;
  const nu = c0.length - 1;
  const nv = d0.length - 1;
  if (nu < 1 || nv < 1) throw new Error("coons: 每条边至少 2 个点");
  if (c1.length !== nu + 1) {
    throw new Error(`coons: c0(${nu + 1}) 与 c1(${c1.length}) 点数不等，u 向网格无法对齐`);
  }
  if (d1.length !== nv + 1) {
    throw new Error(`coons: d0(${nv + 1}) 与 d1(${d1.length}) 点数不等，v 向网格无法对齐`);
  }
  const P00 = c0[0]!;
  const P10 = c0[nu]!;
  const P01 = c1[0]!;
  const P11 = c1[nu]!;
  // 角点一致性：四条边在角点处必须落在同一位置，否则插值出来的面在角上会拧。
  // 容差 1e-6 m（1 µm）——远小于任何可建模尺度，超出即视为装配错误。
  const tol = 1e-6;
  const check = (a: Point3, b: Point3, label: string): void => {
    if (Math.abs(a[0] - b[0]) > tol || Math.abs(a[1] - b[1]) > tol || Math.abs(a[2] - b[2]) > tol) {
      throw new Error(
        `coons: 角点不一致 ${label}（${a.map((v) => v.toFixed(6)).join(",")} vs ${b.map((v) => v.toFixed(6)).join(",")}）`,
      );
    }
  };
  check(P00, d0[0]!, "P00: c0[0] vs d0[0]");
  check(P10, d1[0]!, "P10: c0[-1] vs d1[0]");
  check(P01, d0[nv]!, "P01: c1[0] vs d0[-1]");
  check(P11, d1[nv]!, "P11: c1[-1] vs d1[-1]");

  const out: Point3[] = [];
  for (let j = 0; j <= nv; j++) {
    const v = j / nv;
    for (let i = 0; i <= nu; i++) {
      const u = i / nu;
      // 边界直接复用边上的点（含角点），一律不做二次采样。
      if (j === 0) {
        out.push(c0[i]!);
        continue;
      }
      if (j === nv) {
        out.push(c1[i]!);
        continue;
      }
      if (i === 0) {
        out.push(d0[j]!);
        continue;
      }
      if (i === nu) {
        out.push(d1[j]!);
        continue;
      }
      const C0 = c0[i]!;
      const C1 = c1[i]!;
      const D0 = d0[j]!;
      const D1 = d1[j]!;
      const w00 = (1 - u) * (1 - v);
      const w10 = u * (1 - v);
      const w01 = (1 - u) * v;
      const w11 = u * v;
      const x =
        (1 - v) * C0[0] + v * C1[0] + (1 - u) * D0[0] + u * D1[0]
        - (w00 * P00[0] + w10 * P10[0] + w01 * P01[0] + w11 * P11[0]);
      const y =
        (1 - v) * C0[1] + v * C1[1] + (1 - u) * D0[1] + u * D1[1]
        - (w00 * P00[1] + w10 * P10[1] + w01 * P01[1] + w11 * P11[1]);
      const z =
        (1 - v) * C0[2] + v * C1[2] + (1 - u) * D0[2] + u * D1[2]
        - (w00 * P00[2] + w10 * P10[2] + w01 * P01[2] + w11 * P11[2]);
      out.push([x, y, z]);
    }
  }
  return out;
}

/** 点阵的 Newell 平均法线（用于 `depth` 定向）。 */
export function gridNormal(points: readonly Point3[], nu: number, nv: number): THREE.Vector3 {
  const n = new THREE.Vector3();
  const at = (i: number, j: number): Point3 => points[j * (nu + 1) + i]!;
  // 沿 u、v 两侧各取一条边界环的 Newell 法线再平均：比整片 Newell 稳（片可能弯曲）。
  const accumulate = (get: (k: number, m: number) => Point3): void => {
    for (let i = 0; i < nu; i++) {
      const a = get(i, 0);
      const b = get(i + 1, 0);
      n.x += (a[1] - b[1]) * (a[2] + b[2]);
      n.y += (a[2] - b[2]) * (a[0] + b[0]);
      n.z += (a[0] - b[0]) * (a[1] + b[1]);
    }
    for (let j = 0; j < nv; j++) {
      const a = get(0, j);
      const b = get(0, j + 1);
      n.x += (a[1] - b[1]) * (a[2] + b[2]);
      n.y += (a[2] - b[2]) * (a[0] + b[0]);
      n.z += (a[0] - b[0]) * (a[1] + b[1]);
    }
  };
  accumulate(at);
  if (n.lengthSq() < 1e-20) return new THREE.Vector3(0, 0, 1);
  return n.normalize();
}

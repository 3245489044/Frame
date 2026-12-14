/**
 * 域内形变合成：给任意映射套一层参数域里的椭圆衰减区。
 *
 * 这是「形」的唯一入口。拓扑不知道鼻梁和颧弓的区别，只知道这里有位移；
 * 同一个基元换个中心、半径、旋转角，就是眉弓、眶下缘、下颌线或颧弓。
 *
 * 核函数 `(1 − r²)^falloff` 在 `r = 1` 处有 `falloff` 阶零点：默认 3 时二阶导也归零，
 * 隆起边缘与周围皮面相切，不会像高斯那样在截断处留一道环形台阶。
 */

import type { ParamMap, ParamPoint } from "./types.js";

export interface FieldBump {
  readonly id?: string;
  /** 椭圆中心（域坐标；`v` 是环向坐标，按 1 环绕）。 */
  readonly u: number;
  readonly v: number;
  /** 椭圆半径 `[u 向, v 向]`，域单位。 */
  readonly radius: readonly [number, number];
  /** 峰值位移（米）。正为外凸，负为内凹。 */
  readonly height: number;
  /** 椭圆长轴旋转角（弧度），默认 0。斜向的眉弓、颧弓、下颌线靠它。 */
  readonly angle?: number;
  /** 衰减核指数，默认 3。越大越接近平顶、边缘越陡。 */
  readonly falloff?: number;
  /** 同时在 `v → 0.5 − v` 处镜像一份：左右对称只写一侧。 */
  readonly mirror?: boolean;
}

export interface ParamFieldSpec {
  readonly bumps: readonly FieldBump[];
}

/**
 * 给任意映射套一层域内形变：`raw(u,v) = base(u,v).point + base(u,v).normal · field(u,v)`。
 *
 * 位移会改变曲面朝向，所以法线必须重算——这里用域内的数值差分叉积重新求，
 * 朝向符号按正面（`v=0.25` → `+z`）一次定死，与 `createProfileMap` 同一口径。
 */
export function composeFieldMap(base: ParamMap, field: ParamFieldSpec): ParamMap {
  const bumps = field.bumps;
  if (bumps.length === 0) return base;

  const displace = (u: number, v: number): number => {
    let sum = 0;
    for (const bump of bumps) {
      const falloff = Math.max(1, bump.falloff ?? 3);
      const ru = Math.max(1e-6, Math.abs(bump.radius[0]));
      const rv = Math.max(1e-6, Math.abs(bump.radius[1]));
      const angle = bump.angle ?? 0;
      const cosA = Math.cos(angle);
      const sinA = Math.sin(angle);
      const visits = bump.mirror ? 2 : 1;
      for (let k = 0; k < visits; k++) {
        const vc = k === 0 ? bump.v : 0.5 - bump.v;
        let dv = v - vc;
        dv -= Math.round(dv);
        if (Math.abs(dv) > rv) continue;
        const duN = (u - bump.u) / ru;
        const dvN = dv / rv;
        const duR = duN * cosA + dvN * sinA;
        const dvR = -duN * sinA + dvN * cosA;
        const r2 = duR * duR + dvR * dvR;
        if (r2 >= 1) continue;
        sum += bump.height * Math.pow(1 - r2, falloff);
      }
    }
    return sum;
  };

  const rawPoint = (u: number, v: number): ParamPoint => {
    const sample = base(u, v);
    const d = displace(u, v);
    if (d === 0) return sample.point;
    return [
      sample.point[0] + sample.normal[0] * d,
      sample.point[1] + sample.normal[1] * d,
      sample.point[2] + sample.normal[2] * d,
    ];
  };

  const h = 1e-3;
  const dU = (u: number, v: number): ParamPoint => {
    const a = rawPoint(Math.min(1, u + h), v);
    const b = rawPoint(Math.max(0, u - h), v);
    return [a[0] - b[0], a[1] - b[1], a[2] - b[2]];
  };
  const dV = (u: number, v: number): ParamPoint => {
    const a = rawPoint(u, (v + h) % 1);
    const b = rawPoint(u, (v - h + 1) % 1);
    return [a[0] - b[0], a[1] - b[1], a[2] - b[2]];
  };
  const crossOf = (ax: ParamPoint, bx: ParamPoint): ParamPoint => [
    ax[1] * bx[2] - ax[2] * bx[1],
    ax[2] * bx[0] - ax[0] * bx[2],
    ax[0] * bx[1] - ax[1] * bx[0],
  ];

  // 朝向探针：正面（v=0.25 → +z）法线的 z 分量必须为正。
  const probe = crossOf(dU(0.5, 0.25), dV(0.5, 0.25));
  const sign = probe[2] < 0 ? -1 : 1;

  return (u: number, v: number) => {
    const point = rawPoint(u, v);
    const n = crossOf(dU(u, v), dV(u, v));
    const nx = n[0] * sign;
    const ny = n[1] * sign;
    const nz = n[2] * sign;
    const length = Math.hypot(nx, ny, nz) || 1;
    return { point, normal: [nx / length, ny / length, nz / length] };
  };
}

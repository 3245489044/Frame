/**
 * 参数域映射构建：控制点网（net）/ 截面站表（profile）→ `ParamMap`。
 *
 * Hermite 插值与切线限制（Fritsch–Butland 型）来自 `math/splines.js`：
 * 切线限制在极值点（两侧差分异号）归零，同号则不超过两侧较小斜率的 3 倍，避免过冲振荡。
 */

import { hermite, limitTangent } from "../../math/splines.js";
import type {
  NetMapSpec,
  ParamMap,
  ParamMapSample,
  ParamPoint,
  ProfileMapSpec,
} from "./types.js";

/**
 * 控制点网映射。形状由控制点 + 双样条插值给出，样条在控制点之间是 C¹ 的，
 * 曲率沿整张皮连续变化，没有任何一处需要「收口」。
 */
export function createNetMap(spec: NetMapSpec): ParamMap {
  const stations = [...spec.stations].sort((a, b) => a.t - b.t);
  if (stations.length < 2) throw new Error("paramGrid: net 映射至少需要 2 行控制点");
  const n = stations[0]!.points.length;
  if (n < 3) throw new Error("paramGrid: net 每行至少 3 个控制点");
  for (let k = 0; k < stations.length; k++) {
    if (stations[k]!.points.length !== n) {
      throw new Error(`paramGrid: net 第 ${k} 行控制点数量 ${stations[k]!.points.length} 与首行 ${n} 不一致`);
    }
  }
  const vc = spec.vColumns ? [...spec.vColumns] : Array.from({ length: n }, (_, i) => i / n);
  if (vc.length !== n) throw new Error(`paramGrid: vColumns 长度 ${vc.length} 与控制点数 ${n} 不一致`);
  for (let i = 0; i < n; i++) {
    if (!Number.isFinite(vc[i]!) || vc[i]! < 0 || vc[i]! >= 1) {
      throw new Error(`paramGrid: vColumns[${i}] 必须落在 [0,1)`);
    }
    if (i > 0 && vc[i]! <= vc[i - 1]!) throw new Error(`paramGrid: vColumns 必须严格升序`);
  }

  // v 按 1 环绕：把下标映射成单调的参数值，负下标自动落到上一圈。
  const vAt = (index: number): number => {
    const m = ((index % n) + n) % n;
    return vc[m]! + Math.floor(index / n);
  };
  const pointOf = (row: number, index: number): ParamPoint => {
    const m = ((index % n) + n) % n;
    return stations[row]!.points[m]!;
  };

  /** 在第 `row` 行上按 `v` 取点（v 方向周期样条）。 */
  const alongV = (row: number, v: number): ParamPoint => {
    const v0 = vc[0]!;
    let x = v0 + (((v - v0) % 1) + 1) % 1;
    if (x >= v0 + 1) x -= 1;
    let i = 0;
    while (i < n - 1 && vAt(i + 1) <= x) i++;
    const h = vAt(i + 1) - vAt(i);
    const s = h > 1e-12 ? (x - vAt(i)) / h : 0;
    const p0 = pointOf(row, i - 1);
    const p1 = pointOf(row, i);
    const p2 = pointOf(row, i + 1);
    const p3 = pointOf(row, i + 2);
    const hL = vAt(i) - vAt(i - 1);
    const hR = vAt(i + 2) - vAt(i + 1);
    const out: number[] = [];
    for (let c = 0; c < 3; c++) {
      const dL = hL > 1e-12 ? (p1[c]! - p0[c]!) / hL : 0;
      const dC = h > 1e-12 ? (p2[c]! - p1[c]!) / h : 0;
      const dR = hR > 1e-12 ? (p3[c]! - p2[c]!) / hR : 0;
      out.push(hermite(p1[c]!, p2[c]!, limitTangent(dL, dC), limitTangent(dC, dR), h, s));
    }
    return [out[0]!, out[1]!, out[2]!];
  };

  const ts = stations.map((s) => s.t);
  const evalPoint = (u: number, v: number): ParamPoint => {
    const t = Math.min(1, Math.max(0, Number.isFinite(u) ? u : 0));
    let i = 0;
    while (i < stations.length - 2 && ts[i + 1]! < t) i++;
    const h = ts[i + 1]! - ts[i]!;
    const s = h > 1e-12 ? Math.min(1, Math.max(0, (t - ts[i]!) / h)) : 0;
    const y0 = Math.max(0, i - 1);
    const y3 = Math.min(stations.length - 1, i + 2);
    const P0 = alongV(y0, v);
    const P1 = alongV(i, v);
    const P2 = alongV(Math.min(stations.length - 1, i + 1), v);
    const P3 = alongV(y3, v);
    const hL = ts[i]! - ts[y0]!;
    const hR = ts[y3]! - ts[Math.min(stations.length - 1, i + 1)]!;
    const out: number[] = [];
    for (let c = 0; c < 3; c++) {
      const dC = h > 1e-12 ? (P2[c]! - P1[c]!) / h : 0;
      // 只有两行时 hL = hR = 0，若取 0 会让切线归零、插值退化成 smoothstep（实测 y 偏 19 mm）。
      // 端点没有邻居时直接用本段差分，串行区域才是线性。
      const dL = hL > 1e-12 ? (P1[c]! - P0[c]!) / hL : dC;
      const dR = hR > 1e-12 ? (P3[c]! - P2[c]!) / hR : dC;
      out.push(hermite(P1[c]!, P2[c]!, limitTangent(dL, dC), limitTangent(dC, dR), h, s));
    }
    return [out[0]!, out[1]!, out[2]!];
  };

  const h = 1e-3;
  const crossOf = (a: ParamPoint, b: ParamPoint): ParamPoint => [
    a[1] * b[2] - a[2] * b[1],
    a[2] * b[0] - a[0] * b[2],
    a[0] * b[1] - a[1] * b[0],
  ];
  const du = (u: number, v: number): ParamPoint => {
    const a = evalPoint(Math.min(1, u + h), v);
    const b = evalPoint(Math.max(0, u - h), v);
    return [a[0] - b[0], a[1] - b[1], a[2] - b[2]];
  };
  const dv = (u: number, v: number): ParamPoint => {
    const a = evalPoint(u, (v + h) % 1);
    const b = evalPoint(u, (v - h + 1) % 1);
    return [a[0] - b[0], a[1] - b[1], a[2] - b[2]];
  };
  const probe = crossOf(du(0.5, 0.25), dv(0.5, 0.25));
  const sign = probe[2] < 0 ? -1 : 1;

  return (u: number, v: number): ParamMapSample => {
    const point = evalPoint(u, v);
    const nv = crossOf(du(u, v), dv(u, v));
    const nx = nv[0] * sign;
    const ny = nv[1] * sign;
    const nz = nv[2] * sign;
    const length = Math.hypot(nx, ny, nz) || 1;
    return { point, normal: [nx / length, ny / length, nz / length] };
  };
}

/**
 * 把「沿母线排布的截面站表」变成参数域映射。
 *
 * 站表与放样族 `sweep` 吃的是**同一份数据**（`expandSweepProfile` 的输出），
 * 所以形状不会漂：sweep 用它建网格，这里用它当映射。谁也不用抄谁的公式。
 *
 * 口径与头壳一致：`v` 绕一圈，`v=0` → +x，`v=0.25` → +z（正面），`v=0.5` → −x。
 */
export function createProfileMap(spec: ProfileMapSpec): ParamMap {
  const stations = [...spec.stations].sort((a, b) => a.t - b.t);
  if (stations.length < 2) throw new Error("paramGrid: profile 映射至少需要 2 个站");

  const stationAt = (u: number) => {
    const t = Math.min(1, Math.max(0, Number.isFinite(u) ? u : 0));
    let i = 0;
    while (i < stations.length - 2 && stations[i + 1]!.t < t) i++;
    const a = stations[i]!;
    const b = stations[Math.min(i + 1, stations.length - 1)]!;
    const span = b.t - a.t;
    const f = span > 1e-9 ? Math.min(1, Math.max(0, (t - a.t) / span)) : 0;
    return {
      cx: a.center[0] + (b.center[0] - a.center[0]) * f,
      cy: a.center[1] + (b.center[1] - a.center[1]) * f,
      cz: a.center[2] + (b.center[2] - a.center[2]) * f,
      rx: a.radii[0] + (b.radii[0] - a.radii[0]) * f,
      rz: a.radii[1] + (b.radii[1] - a.radii[1]) * f,
      power: (a.power ?? 2) + ((b.power ?? 2) - (a.power ?? 2)) * f,
      flat: (a.flat ?? 0) + ((b.flat ?? 0) - (a.flat ?? 0)) * f,
    };
  };

  const evalPoint = (u: number, v: number): ParamPoint => {
    const s = stationAt(u);
    const angle = v * Math.PI * 2;
    const cos = Math.cos(angle);
    const sin = Math.sin(angle);
    const exponent = 2 / Math.max(2, s.power);
    const ex = Math.sign(cos) * Math.pow(Math.abs(cos), exponent);
    const ez = Math.sign(sin) * Math.pow(Math.abs(sin), exponent);
    // 正面压平：只压 +z 侧，随 |x| 衰减，中线压得最多、侧颊不受影响。
    // 权重必须用**横向归一化位置的四次方**而不是 `cos²`：二次方在侧颊中段
    // 斜率最大，3/4 视角下会读成一道斜向折痕（实测过）；四次方把过渡推到靠外侧，
    // 中线一段近乎平顶，出来的是一块面而不是一个凹槽。
    const face = Math.max(0, sin);
    const q = Math.abs(ex);
    const qq = q * q;
    const squash = 1 - s.flat * face * (1 - qq * qq);
    return [s.cx + s.rx * ex, s.cy, s.cz + s.rz * ez * squash];
  };

  // 朝向探针：正面（v=0.25 → +z）的法线应当朝外。整个映用一个符号定死，不逐点判断。
  const probe = (() => {
    const h = 1e-3;
    const pu = evalPoint(0.5 + h, 0.25);
    const pd = evalPoint(0.5 - h, 0.25);
    const qa = evalPoint(0.5, 0.25 + h);
    const qb = evalPoint(0.5, 0.25 - h);
    const ax = pu[0] - pd[0];
    const ay = pu[1] - pd[1];
    const az = pu[2] - pd[2];
    const bx = qa[0] - qb[0];
    const by = qa[1] - qb[1];
    const bz = qa[2] - qb[2];
    // v=0.25 处是正面（+z），外法线的 z 分量必须为正。
    return ax * by - ay * bx;
  })();
  const sign = probe < 0 ? -1 : 1;

  return (u: number, v: number): ParamMapSample => {
    const h = 1e-3;
    const point = evalPoint(u, v);
    const uUp = Math.min(1, u + h);
    const uDn = Math.max(0, u - h);
    const vUp = (v + h) % 1;
    const vDn = (v - h + 1) % 1;
    const pu = evalPoint(uUp, v);
    const pd = evalPoint(uDn, v);
    const qa = evalPoint(u, vUp);
    const qb = evalPoint(u, vDn);
    const ax = pu[0] - pd[0];
    const ay = pu[1] - pd[1];
    const az = pu[2] - pd[2];
    const bx = qa[0] - qb[0];
    const by = qa[1] - qb[1];
    const bz = qa[2] - qb[2];
    const nx = (ay * bz - az * by) * sign;
    const ny = (az * bx - ax * bz) * sign;
    const nz = (ax * by - ay * bx) * sign;
    const length = Math.hypot(nx, ny, nz) || 1;
    return { point, normal: [nx / length, ny / length, nz / length] };
  };
}

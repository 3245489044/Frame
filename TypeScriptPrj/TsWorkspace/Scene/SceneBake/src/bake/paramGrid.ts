/**
 * 参数域网格内核：**拓扑在平的 (u,v) 域里，形状交给映射函数**。
 *
 * 为什么需要它（前面三族各差一步）
 * --------------------------------
 * - 放样（sweep/lathe）：顶点只能落在「第 i 站 × 第 j 列」，没有孔；
 * - 开窗（shellHoles）：能挖孔，但洞缘只能是横竖折线，一圈扇贝；
 * - 面片（patchLayout）：边界自由了，但 Coons 只保证 C0，片多了折痕、片少了角部插值崩。
 *
 * 三次都栽在同一件事上：**把拓扑和形状搅在一起**。规则栅格把拓扑钉在格子上，
 * 分片把拓扑钉在片上，而脸的拓扑其实是「一圈边环套一圈边环」，跟形状无关。
 *
 * 本内核把它们拆开：
 *   - 拓扑：在 (u,v) 平面里定义。u/v 线位置任意指定，孔是域里的一个矩形，
 *     矩形边界按**径向**投到椭圆——逐点一一对应，不产生角部帐篷。
 *   - 形状：一个映射函数 `map(u,v) → 点 + 法线`。换映射就换风格，
 *     拓扑一行不用改。这就是「适配任何风格」。
 *
 * 与另外三族的分工
 * ----------------
 * - `sweep` / `lathe`：整段回转体（肢体、颅底），保留；
 * - `patchLayout`：局部自由边界的补片（鼻翼、耳廓），保留；
 * - 本内核：**整张覆盖型曲面**（脸、身体的皮），孔在域里留。
 *
 * 坐标口径：节点局部坐标（米）。
 */

import * as THREE from "three";

export type ParamPoint = readonly [number, number, number];

export interface ParamMapSample {
  readonly point: ParamPoint;
  /** 外法线（单位向量）。碗壁的凹陷方向取它的反向。 */
  readonly normal: ParamPoint;
}

/** 映射函数：参数域 `(u,v) ∈ [0,1]²` → 三维点 + 外法线。 */
export type ParamMap = (u: number, v: number) => ParamMapSample;

/** 参数域里的一个孔（眼裂、口裂、鼻孔）。 */
export interface ParamHoleSpec {
  readonly id: string;
  readonly uRange: readonly [number, number];
  /** 镜像孔可省略：由 `mirrorOf` 指向的源孔求出来。 */
  readonly vRange?: readonly [number, number];
  /**
   * 环向镜像：`vRange` 取源孔关于 v=0.5 的镜像，即 `[0.5−v1, 0.5−v0]`。
   *
   * 这条是为了消掉「每个手写镜像都要自己推一遍公式」这个长期 bug 位：
   * 环向角 φ 从 +x 起算、v=φ/360，所以 `x→−x` 的镜像是 **v → 0.5−v**，不是 `1−v`。
   * 参数域里的镜像由烘焙器统一做，配方里只写「eyeL 是 eyeR 的镜像」。
   * 其余字段（shape/innerScale/taper/rings/depth/uRange）照常从本孔读，可与源孔不同。
   */
  readonly mirrorOf?: string;
  /** 内孔形状：椭圆，或带眼角尖的杏仁。 */
  readonly shape?: "ellipse" | "almond";
  /** 内孔相对外框椭圆的缩放 `[横向, 纵向]`。默认 `[0.78, 0.55]`。 */
  readonly innerScale?: readonly [number, number];
  /** 杏仁的收尖强度：`y *= 1 - taper·|cos φ|^1.6`。默认 0.42。 */
  readonly taper?: number;
  /** 碗壁环数，默认 5。 */
  readonly rings?: number;
  /** 深度（米，沿法线**反向**）。默认 0.0045。 */
  readonly depth?: number | readonly [number, number];
}

export interface ParamGridSpec {
  readonly map: ParamMap;
  /** 默认 u 向格子数（会被孔边界插入改变）。 */
  readonly nu?: number;
  /** 默认 v 向格子数。 */
  readonly nv?: number;
  /** 自定义 u 线（归一化 0..1）；给定时忽略 `nu`。 */
  readonly uLines?: readonly number[];
  /** 自定义 v 线（归一化 0..1）；给定时忽略 `nv`。 */
  readonly vLines?: readonly number[];
  readonly holes?: readonly ParamHoleSpec[];
  /** 背面外推厚度（米）；0 表示单层皮。 */
  readonly thickness?: number;
}

export interface ParamGridStats {
  readonly vertexCount: number;
  readonly triangleCount: number;
  readonly quadCount: number;
  readonly cellCount: number;
  readonly holeCount: number;
  readonly holeBoundaryEdges: number;
  readonly openBoundaryEdges: number;
  readonly nonManifoldEdges: number;
  readonly minDepth: number;
}

export interface ParamGridResult {
  readonly geometry: THREE.BufferGeometry;
  readonly stats: ParamGridStats;
}

/** 截面站：`center` + 半轴 `radii`，`power` 是超椭圆指数（2 = 椭圆）。 */
export interface ProfileStation {
  readonly t: number;
  readonly center: readonly [number, number, number];
  /** `[横向半轴, 纵深半轴]`，与放样族 `radii` 同口径。 */
  readonly radii: readonly [number, number];
  readonly power?: number;
  /**
   * 正面压平量 `0..1`：沿中线把 +z 侧压下去，两侧保留。
   *
   * 回转体处处曲率相同，正脸是个滚圆的面——上面任何局部隆起都只会读成「鼓包上
   * 再鼓一块」。真实的脸正面是**扁**的、两侧是圆的，这个差就是「像不像脸」的分界。
   * 压平量随横向位置衰减（`|cos|` 越大压得越少），所以压出来的面与侧颊相切，不起折。
   */
  readonly flat?: number;
}

export interface ProfileMapSpec {
  readonly type: "profile";
  readonly stations: readonly ProfileStation[];
}

/** 控制网的一「行」：一条沿母线位置的剖面，`points` 按 `vColumns` 逐个给点。 */
export interface NetStation {
  readonly t: number;
  readonly points: readonly ParamPoint[];
}

/**
 * 控制点网映射。
 *
 * 与 `profile` 的根本差别不在「加不加位移」，而在**过渡由谁保证**：
 * `profile + field` 里每个基元是紧支撑衰减核，必须在边界归零，于是边界附近必然
 * 出现一圈曲率峰（硬光下就是「贴片轮廓」）；这里形状由控制点 + 双样条插值给出，
 * 样条在控制点之间是 C¹ 的，曲率沿整张皮连续变化，没有任何一处需要「收口」。
 *
 * 代价是网要有人给。好在它是可读的：每一列就是一条被设计过的剖面。
 */
export interface NetMapSpec {
  readonly type: "net";
  /** 至少 2 行；每行 `points` 数量必须相同。 */
  readonly stations: readonly NetStation[];
  /** 每列对应的 `v` 参数（升序、`[0,1)`）；省略则等分。允许非均匀，正面可加密。 */
  readonly vColumns?: readonly number[];
}

/** 三次 Hermite，切线由相邻点差分给——即 Catmull-Rom 的非均匀推广。 */
function hermite(p0: number, p1: number, m0: number, m1: number, h: number, s: number): number {
  const s2 = s * s;
  const s3 = s2 * s;
  return (
    (2 * s3 - 3 * s2 + 1) * p0 +
    (s3 - 2 * s2 + s) * h * m0 +
    (-2 * s3 + 3 * s2) * p1 +
    (s3 - s2) * h * m1
  );
}

/**
 * 切线限制（Fritsch–Butland 型）。
 *
 * 纯 Catmull-Rom 的切线取两侧差分平均，在控制行距小于特征尺度时会**过冲**：
 * 4.1 mm 行距配 7 mm 半高的剖面窗，插值会在陡变段冲出振荡，整张脸变成百叶窗（实测）。
 * 限制规则：两侧差分异号（极值点）直接归零；同号则不超过两侧较小斜率的 3 倍。
 * 归零之后极值处是平顶而不是尖峰——鼻子顶部本来就该是圆的。
 */
function limitTangent(dPrev: number, dNext: number): number {
  if (dPrev * dNext <= 0) return 0;
  const avg = (dPrev + dNext) / 2;
  const bound = 3 * Math.min(Math.abs(dPrev), Math.abs(dNext));
  return Math.sign(avg) * Math.min(Math.abs(avg), bound);
}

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

  return (u: number, v: number) => {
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

  return (u: number, v: number) => {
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


/**
 * 域内形变基元：参数域里的一个椭圆衰减区，`height` 沿外法线位移（正凸负凹）。
 *
 * 这是「形」的唯一入口。拓扑不知道鼻梁和颧弓的区别，只知道这里有位移；
 * 同一个基元换个中心、半径、旋转角，就是眉弓、眶下缘、下颌线或颧弓。
 *
 * 核函数 `(1 − r²)^falloff` 在 `r = 1` 处有 `falloff` 阶零点：默认 3 时二阶导也归零，
 * 隆起边缘与周围皮面相切，不会像高斯那样在截断处留一道环形台阶。
 */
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

/**
 * 顶点合并容差（米）。
 *
 * 孔边界有两条到达路径（矩形边直取 vs 值 / 椭圆环由 atan2 反算），同一个物理点会差
 * 1–3 µm——那是 `atan2 → sin` 往返的舍入，不是形状。1 µm 的容差兜不住，留在网格里
 * 就是几个 1e-10 的近退化三角（门禁按零面积拒）。50 µm 远小于任何可见特征
 * （眼裂尖端相邻点仍有 0.3 mm 间距），既能吞掉舍入又不误合真点。
 */
const WELD = 1e-5;

function uniqueSorted(values: readonly number[], tol = 1e-6): number[] {
  const sorted = [...values].sort((a, b) => a - b);
  const out: number[] = [];
  for (const value of sorted) {
    if (out.length === 0 || value - out[out.length - 1]! > tol) out.push(value);
  }
  return out;
}

/** smoothstep：两端导数归零，碗沿与皮面相切。 */
function smoothstep(t: number): number {
  const x = Math.min(1, Math.max(0, t));
  return x * x * (3 - 2 * x);
}

function depthAt(depth: number | readonly [number, number] | undefined, t: number): number {
  if (depth === undefined) return 0.0045 * smoothstep(t);
  if (typeof depth === "number") return depth * smoothstep(t);
  const [from, to] = depth;
  return from + (to - from) * smoothstep(t);
}

function indexOfLine(lines: readonly number[], value: number): number {
  let best = 0;
  let bestDelta = Infinity;
  for (let i = 0; i < lines.length; i++) {
    const delta = Math.abs(lines[i]! - value);
    if (delta < bestDelta) {
      bestDelta = delta;
      best = i;
    }
  }
  return best;
}

/**
 * 铺一张覆盖型网格。
 *
 * 孔的处理分两段，都在参数域里做：
 * 1. **外塌**：孔矩形的每条边按**径向**（相对矩形中心）投到内切椭圆上。
 *    径向是一一对应且单调的，所以不会像「按边逐点匹配」那样在角上拽出帐篷脊。
 * 2. **碗**：椭圆再收到内孔（椭圆或杏仁），沿线按 smoothstep 推深度，形成真凹陷。
 *    内孔内部不铺面——那是孔。
 */
/**
 * 展开 `mirrorOf`：把镜像孔的 vRange 解成源孔关于 v=0.5 的镜像。
 *
 * 在**取线之前**做，所以镜像孔和手写孔最终落到的 v 线与格子完全一致；
 * 源孔必须排在前面（同一份配方里的阅读顺序 = 数据依赖顺序，不做事后重排）。
 */
function resolveMirroredHoles(
  holes: readonly ParamHoleSpec[],
): readonly (ParamHoleSpec & { vRange: readonly [number, number] })[] {
  const out: (ParamHoleSpec & { vRange: readonly [number, number] })[] = [];
  const byId = new Map<string, ParamHoleSpec & { vRange: readonly [number, number] }>();
  for (const hole of holes) {
    const source = hole.mirrorOf !== undefined ? byId.get(hole.mirrorOf) : undefined;
    if (hole.mirrorOf !== undefined && !source) {
      throw new Error(
        `paramGrid: holes 的 ${hole.id}.mirrorOf="${hole.mirrorOf}" 必须指向**排在它前面**的孔`,
      );
    }
    const vRange = source !== undefined
      ? ([0.5 - source.vRange[1], 0.5 - source.vRange[0]] as const)
      : hole.vRange;
    if (!vRange) throw new Error(`paramGrid: holes 的 ${hole.id} 缺少 vRange（非镜像孔必须显式给）`);
    const resolved = { ...hole, vRange } as ParamHoleSpec & { vRange: readonly [number, number] };
    out.push(resolved);
    byId.set(resolved.id, resolved);
  }
  return out;
}

export function buildParamGrid(spec: ParamGridSpec): ParamGridResult {
  const holes = resolveMirroredHoles(spec.holes ?? []);

  // ── 参数线：孔的边界必须成为线，否则孔边对不上格子 ──
  const uSeed: number[] = [];
  const vSeed: number[] = [];
  if (spec.uLines) uSeed.push(...spec.uLines);
  else {
    const n = Math.max(2, Math.round(spec.nu ?? 24));
    for (let i = 0; i <= n; i++) uSeed.push(i / n);
  }
  if (spec.vLines) vSeed.push(...spec.vLines);
  else {
    const n = Math.max(2, Math.round(spec.nv ?? 24));
    for (let i = 0; i <= n; i++) vSeed.push(i / n);
  }
  for (const hole of holes) {
    uSeed.push(hole.uRange[0], hole.uRange[1]);
    vSeed.push(hole.vRange[0], hole.vRange[1]);
  }
  const us = uniqueSorted(uSeed);
  const vs = uniqueSorted(vSeed);

  // ── 顶点池：位置去重。孔边与外部格子用同一 uv 采样，位置相同则索引相同 ──
  //
  // 去重键不能是「取整格」，否则落在格子分界上的两个同一点会被分到相邻格
  // （实测：椭圆点 y=−8937.5 µm，一段路径取成 −8937、另一段 −8938，于是零点面上
  // 留了 8 个 2.5e-11 的近退化三角）。这里改成查 3×3×3 邻域、按真实距离判等。
  const positions: number[] = [];
  const uvs: number[] = [];
  const weldGrid = new Map<string, number[]>();
  const cellOf = (value: number): number => Math.round(value / WELD);
  const addVertex = (point: ParamPoint, u: number, v: number): number => {
    const cx = cellOf(point[0]);
    const cy = cellOf(point[1]);
    const cz = cellOf(point[2]);
    for (let dx = -1; dx <= 1; dx++) {
      for (let dy = -1; dy <= 1; dy++) {
        for (let dz = -1; dz <= 1; dz++) {
          const list = weldGrid.get(`${cx + dx},${cy + dy},${cz + dz}`);
          if (!list) continue;
          for (const index of list) {
            const ddx = positions[index * 3]! - point[0];
            const ddy = positions[index * 3 + 1]! - point[1];
            const ddz = positions[index * 3 + 2]! - point[2];
            if (ddx * ddx + ddy * ddy + ddz * ddz <= WELD * WELD) return index;
          }
        }
      }
    }
    const index = positions.length / 3;
    positions.push(point[0], point[1], point[2]);
    uvs.push(u, v);
    const key = `${cx},${cy},${cz}`;
    const bucket = weldGrid.get(key);
    if (bucket) bucket.push(index);
    else weldGrid.set(key, [index]);
    return index;
  };

  const indices: number[] = [];
  // 逐三角校验：任何一个顶点重合都直接丢——包含**对角**重合（a===c / b===d）。
  // 只判相邻边的话会漏掉「四边形塌成一条线」的情况，输出 `(a,b,a)` 这种零面积三角。
  const pushTri = (a: number, b: number, c: number): void => {
    if (a !== b && b !== c && c !== a) indices.push(a, b, c);
  };
  const pushQuad = (a: number, b: number, c: number, d: number): void => {
    pushTri(a, b, c);
    pushTri(a, c, d);
  };

  const holeSpans = holes.map((hole) => ({
    hole,
    i0: indexOfLine(us, hole.uRange[0]),
    i1: indexOfLine(us, hole.uRange[1]),
    j0: indexOfLine(vs, hole.vRange[0]),
    j1: indexOfLine(vs, hole.vRange[1]),
  }));

  const coveredCells = new Set<string>();
  for (const span of holeSpans) {
    for (let i = span.i0; i < span.i1; i++) {
      for (let j = span.j0; j < span.j1; j++) coveredCells.add(`${i},${j}`);
    }
  }

  // ── 常规格子 ──
  let cellCount = 0;
  for (let i = 0; i < us.length - 1; i++) {
    for (let j = 0; j < vs.length - 1; j++) {
      cellCount++;
      if (coveredCells.has(`${i},${j}`)) continue;
      const u0 = us[i]!;
      const u1 = us[i + 1]!;
      const v0 = vs[j]!;
      const v1 = vs[j + 1]!;
      const a = addVertex(spec.map(u0, v0).point, u0, v0);
      const b = addVertex(spec.map(u1, v0).point, u1, v0);
      const c = addVertex(spec.map(u1, v1).point, u1, v1);
      const d = addVertex(spec.map(u0, v1).point, u0, v1);
      pushQuad(a, b, c, d);
    }
  }

  // ── 孔：外塌 + 碗 ──
  let minDepth = 0;
  let holeBoundaryEdges = 0;
  for (const span of holeSpans) {
    const { hole, i0, i1, j0, j1 } = span;
    const uc = (us[i0]! + us[i1]!) / 2;
    const vc = (vs[j0]! + vs[j1]!) / 2;
    const au = (us[i1]! - us[i0]!) / 2;
    const av = (vs[j1]! - vs[j0]!) / 2;
    if (au <= 0 || av <= 0) continue;

    // 矩形边界（沿四条边，逆时针，角点不重复）
    const ring: Array<readonly [number, number]> = [];
    for (let i = i0; i < i1; i++) ring.push([us[i]!, vs[j0]!]);
    for (let j = j0; j < j1; j++) ring.push([us[i1]!, vs[j]!]);
    for (let i = i1; i > i0; i--) ring.push([us[i]!, vs[j1]!]);
    for (let j = j1; j > j0; j--) ring.push([us[i0]!, vs[j]!]);
    const n = ring.length;

    const [sx, sy] = hole.innerScale ?? [0.78, 0.55];
    const taper = hole.taper ?? 0.42;
    const rings = Math.max(1, Math.round(hole.rings ?? 5));
    const almond = hole.shape === "almond";

    // 每个边界点的「径向角」——相对矩形中心，在椭圆度量下
    const angles: number[] = [];
    for (const [u, v] of ring) {
      angles.push(Math.atan2((v - vc) / av, (u - uc) / au));
    }

    const ellipseUv = (k: number): readonly [number, number] => [
      uc + au * Math.cos(angles[k]!),
      vc + av * Math.sin(angles[k]!),
    ];
    const innerUv = (k: number): readonly [number, number] => {
      const phi = angles[k]!;
      let cos = Math.cos(phi);
      const sin = Math.sin(phi);
      // 杏仁收尖：`u` 方向（脸面上是「眼睛高度」）在水平两端收到 0，眼角才是尖的。
      if (almond) cos *= 1 - taper * Math.pow(Math.abs(sin), 1.6);
      return [uc + au * sx * cos, vc + av * sy * sin];
    };

    // 外塌：矩形边 → 椭圆，按径向逐点连
    const cols = Math.max(1, Math.round((rings * 2) / 3));
    const outerGrid: number[][] = [];
    const innerGrid: number[][] = [];
    for (let c = 0; c <= cols; c++) {
      const t = c / cols;
      const row: number[] = [];
      for (let k = 0; k < n; k++) {
        const [ru, rv] = ring[k]!;
        const [eu, ev] = ellipseUv(k);
        const u = ru + (eu - ru) * t;
        const v = rv + (ev - rv) * t;
        row.push(addVertex(spec.map(u, v).point, u, v));
      }
      outerGrid.push(row);
    }
    for (let c = 0; c < cols; c++) {
      for (let k = 0; k < n; k++) {
        const k2 = (k + 1) % n;
        pushQuad(outerGrid[c]![k]!, outerGrid[c]![k2]!, outerGrid[c + 1]![k2]!, outerGrid[c + 1]![k]!);
      }
    }

    // 碗：椭圆 → 内孔，沿法线反向推深度
    const bowl: number[][] = [];
    for (let r = 0; r <= rings; r++) {
      const t = r / rings;
      const drop = depthAt(hole.depth, t);
      if (drop > minDepth) minDepth = drop;
      const row: number[] = [];
      for (let k = 0; k < n; k++) {
        const [eu, ev] = ellipseUv(k);
        const [iu, iv] = innerUv(k);
        const u = eu + (iu - eu) * t;
        const v = ev + (iv - ev) * t;
        const sample = spec.map(u, v);
        const point: ParamPoint = [
          sample.point[0] - sample.normal[0] * drop,
          sample.point[1] - sample.normal[1] * drop,
          sample.point[2] - sample.normal[2] * drop,
        ];
        row.push(addVertex(point, u, v));
      }
      bowl.push(row);
    }
    for (let r = 0; r < rings; r++) {
      for (let k = 0; k < n; k++) {
        const k2 = (k + 1) % n;
        pushQuad(bowl[r]![k]!, bowl[r]![k2]!, bowl[r + 1]![k2]!, bowl[r + 1]![k]!);
      }
    }
    holeBoundaryEdges += n;
  }

  // ── 朝向：以第一个三角形为准，和映射法线同向 ──
  const probeA = positions.slice(0, 3) as [number, number, number];
  const probeB = positions.slice(3, 6) as [number, number, number];
  const probeC = positions.slice(6, 9) as [number, number, number];
  const ex = probeB[0] - probeA[0];
  const ey = probeB[1] - probeA[1];
  const ez = probeB[2] - probeA[2];
  const fx = probeC[0] - probeA[0];
  const fy = probeC[1] - probeA[1];
  const fz = probeC[2] - probeA[2];
  const gx = ey * fz - ez * fy;
  const gy = ez * fx - ex * fz;
  const gz = ex * fy - ey * fx;
  const mapNormal = spec.map(uvs[0]!, uvs[1]!).normal;
  const flip = gx * mapNormal[0] + gy * mapNormal[1] + gz * mapNormal[2] < 0;
  if (flip) {
    for (let i = 0; i < indices.length; i += 3) {
      const tmp = indices[i + 1]!;
      indices[i + 1] = indices[i + 2]!;
      indices[i + 2] = tmp;
    }
  }

  const geometry = new THREE.BufferGeometry();
  geometry.setAttribute("position", new THREE.Float32BufferAttribute(positions, 3));
  geometry.setAttribute("uv", new THREE.Float32BufferAttribute(uvs, 2));
  geometry.setIndex(indices);
  geometry.computeVertexNormals();

  // ── 统计 ──
  const edgeUse = new Map<string, number>();
  for (let i = 0; i < indices.length; i += 3) {
    const tri = [indices[i]!, indices[i + 1]!, indices[i + 2]!];
    for (let e = 0; e < 3; e++) {
      const a = tri[e]!;
      const b = tri[(e + 1) % 3]!;
      const key = a < b ? `${a}:${b}` : `${b}:${a}`;
      edgeUse.set(key, (edgeUse.get(key) ?? 0) + 1);
    }
  }
  let openBoundaryEdges = 0;
  let nonManifoldEdges = 0;
  for (const count of edgeUse.values()) {
    if (count === 1) openBoundaryEdges++;
    else if (count > 2) nonManifoldEdges++;
  }

  geometry.computeBoundingBox();
  geometry.computeBoundingSphere();

  return {
    geometry,
    stats: {
      vertexCount: positions.length / 3,
      triangleCount: indices.length / 3,
      quadCount: indices.length / 6,
      cellCount,
      holeCount: holes.length,
      holeBoundaryEdges,
      openBoundaryEdges,
      nonManifoldEdges,
      minDepth,
    },
  };
}

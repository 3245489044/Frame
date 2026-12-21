/**
 * 紧凑配方行的解码与包围盒（运行时口径，与历史生成器一致：pos 是零件中心、size 是全尺寸）。
 *
 * 为什么在运行时算：模型参数（span/height/width）不再由任何文件预先写好，
 * 而是由运行时直接量取样品配方得到，所以这套几何量取必须跟着 runtime 走。
 */

export type Vec3 = [number, number, number];

export interface DecodedRow {
  k: string;
  pos: Vec3;
  size?: Vec3;
  mi?: number;
  bevel?: number;
  rot?: Vec3 | null;
  extra?: Record<string, unknown> | null;
  r?: number;
  h?: number;
  len?: number;
  seg?: number;
  fil?: number;
  thick?: number;
  profile?: [number, number][];
  outline?: [number, number][];
  depth?: number;
  spine?: Vec3[];
  radii?: number | number[];
  sides?: number;
  refine?: number;
  rings?: number;
  /** 地坪 f 复用 size/bevel；参数板 n 复用 spine/sides/thick。 */
  sections?: unknown;
  /** 垂条 r */
  from?: Vec3;
  count?: number;
  length?: number;
  spread?: number;
  width?: number;
  widthEnd?: number;
  bend?: number;
  waveCycles?: number;
  waveAmplitude?: number;
  stations?: number;
  /** 结构型 kind 槽（q/h/g/z） */
  loops?: unknown;
  bands?: unknown;
  curves?: unknown;
  patches?: unknown;
  map?: unknown;
  holes?: unknown;
  uLines?: unknown;
  vLines?: unknown;
  nu?: number;
  nv?: number;
  buckets?: unknown;
  parts?: unknown;
  crease?: number;
  ao?: unknown;
}

/** 行尾统一布局 `[rot?, extra?]`：按类型扫描，数字占位（0）忽略。 */
function readTail(items: readonly unknown[]): { rot: Vec3 | null; extra: Record<string, unknown> | null } {
  let rot: Vec3 | null = null;
  let extra: Record<string, unknown> | null = null;
  for (const item of items) {
    if (Array.isArray(item) && item.length === 3 && item.every((v) => typeof v === "number")) {
      rot = [item[0], item[1], item[2]] as Vec3;
    } else if (item && typeof item === "object" && !Array.isArray(item)) {
      extra = item as Record<string, unknown>;
    }
  }
  return { rot, extra };
}

export function decodeRow(row: Array<number | string | object | null>): DecodedRow {
  const k = row[0] === "w" ? "w" : typeof row[0] === "string" ? (row[0] as string) : "c";
  const o = k === "c" ? 0 : 1;
  const d: DecodedRow = { k, pos: [0, 0, 0] };
  if (k === "c" || k === "w") {
    d.pos = row[o] as Vec3;
    d.size = row[o + 1] as Vec3;
    d.mi = row[o + 2] as number;
    d.bevel = row[o + 3] as number;
    const tail = readTail(row.slice(o + 4));
    d.rot = tail.rot;
    d.extra = tail.extra;
    return d;
  }
  if (k === "p") {
    d.pos = row[1] as Vec3; d.r = row[2] as number; d.h = row[3] as number; d.mi = row[4] as number;
    d.seg = row[5] as number; d.fil = row[6] as number;
    const tail = readTail(row.slice(7)); d.rot = tail.rot; d.extra = tail.extra;
    return d;
  }
  if (k === "t") {
    // ["t", pos, r, len, mi, seg, fil, rot?, extra?] —— 第 6 槽是端部圆角 fil（builder pipe.fillet 消费）。
    d.pos = row[1] as Vec3; d.r = row[2] as number; d.len = row[3] as number; d.mi = row[4] as number;
    d.seg = row[5] as number; d.fil = row[6] as number;
    const tail = readTail(row.slice(7)); d.rot = tail.rot; d.extra = tail.extra;
    return d;
  }
  if (k === "l") {
    d.pos = row[1] as Vec3; d.profile = row[2] as [number, number][]; d.mi = row[3] as number;
    d.seg = row[4] as number; d.refine = row[5] as number; d.thick = row[6] as number;
    const tail = readTail(row.slice(7)); d.rot = tail.rot; d.extra = tail.extra;
    return d;
  }
  if (k === "x") {
    // ["x", pos, outline, mi, depth, bevel, rot?, extra?]
    d.pos = row[1] as Vec3; d.outline = row[2] as [number, number][]; d.mi = row[3] as number;
    d.depth = row[4] as number; d.bevel = row[5] as number;
    const tail = readTail(row.slice(6)); d.rot = tail.rot; d.extra = tail.extra;
    return d;
  }
  if (k === "s") {
    // ["s", pos, spine, radii, mi, sides, refine, thick, rot?, extra?]
    d.pos = (row[1] as Vec3) ?? [0, 0, 0]; d.spine = row[2] as Vec3[]; d.radii = row[3] as number | number[];
    d.mi = row[4] as number; d.sides = row[5] as number; d.refine = row[6] as number;
    d.thick = row[7] as number;
    const tail = readTail(row.slice(8)); d.rot = tail.rot; d.extra = tail.extra;
    return d;
  }
  if (k === "e") {
    d.pos = row[1] as Vec3; d.size = row[2] as Vec3; d.mi = row[3] as number;
    d.seg = row[4] as number; d.rings = row[5] as number;
    const tail = readTail(row.slice(6)); d.rot = tail.rot; d.extra = tail.extra;
    return d;
  }
  if (k === "f") {
    // ["f", pos, size, mi, bevel, rot?, extra?]
    d.pos = row[1] as Vec3; d.size = row[2] as Vec3; d.mi = row[3] as number; d.bevel = row[4] as number;
    const tail = readTail(row.slice(5)); d.rot = tail.rot; d.extra = tail.extra;
    return d;
  }
  if (k === "n") {
    // ["n", pos, spine, sections, mi, sides, thickness, rot?, extra?]
    d.pos = row[1] as Vec3; d.spine = row[2] as Vec3[]; d.sections = row[3]; d.mi = row[4] as number;
    d.sides = row[5] as number; d.thick = row[6] as number;
    const tail = readTail(row.slice(7)); d.rot = tail.rot; d.extra = tail.extra;
    return d;
  }
  if (k === "r") {
    // ["r", pos, from, mi, count, length, spread, depth, width, widthEnd, thickness, bend, waveCycles, waveAmplitude, sides, stations, rot?, extra?]
    d.pos = row[1] as Vec3; d.from = row[2] as Vec3; d.mi = row[3] as number;
    d.count = row[4] as number; d.length = row[5] as number; d.spread = row[6] as number; d.depth = row[7] as number;
    d.width = row[8] as number; d.widthEnd = row[9] as number; d.thick = row[10] as number; d.bend = row[11] as number;
    d.waveCycles = row[12] as number; d.waveAmplitude = row[13] as number; d.sides = row[14] as number; d.stations = row[15] as number;
    const tail = readTail(row.slice(16)); d.rot = tail.rot; d.extra = tail.extra;
    return d;
  }
  if (k === "q") {
    d.pos = row[1] as Vec3; d.loops = row[2]; d.bands = row[3]; d.mi = row[4] as number; d.thick = row[5] as number;
    const tail = readTail(row.slice(6)); d.rot = tail.rot; d.extra = tail.extra;
    return d;
  }
  if (k === "h") {
    d.pos = row[1] as Vec3; d.curves = row[2]; d.patches = row[3]; d.bands = row[4]; d.mi = row[5] as number; d.thick = row[6] as number;
    const tail = readTail(row.slice(7)); d.rot = tail.rot; d.extra = tail.extra;
    return d;
  }
  if (k === "g") {
    d.pos = row[1] as Vec3; d.map = row[2]; d.holes = row[3]; d.uLines = row[4]; d.vLines = row[5]; d.mi = row[6] as number;
    d.nu = row[7] as number; d.nv = row[8] as number; d.thick = row[9] as number;
    const tail = readTail(row.slice(10)); d.rot = tail.rot; d.extra = tail.extra;
    return d;
  }
  if (k === "z") {
    d.pos = row[1] as Vec3; d.buckets = row[2]; d.parts = row[3]; d.crease = row[4] as number; d.ao = row[5];
    const tail = readTail(row.slice(6)); d.rot = tail.rot; d.extra = tail.extra;
    return d;
  }
  throw new Error(`archetype/unknown-row: 未知行类型 ${k}`);
}

/** 旋转矩阵（Euler XYZ，弧度），R = Rz·Ry·Rx */
export function rotSigned(rot?: Vec3 | null): number[][] {
  if (!rot) return [[1, 0, 0], [0, 1, 0], [0, 0, 1]];
  const [rx, ry, rz] = rot;
  const cx = Math.cos(rx), sx = Math.sin(rx);
  const cy = Math.cos(ry), sy = Math.sin(ry);
  const cz = Math.cos(rz), sz = Math.sin(rz);
  return [
    [cz * cy, cz * sy * sx - sz * cx, cz * sy * cx + sz * sx],
    [sz * cy, sz * sy * sx + cz * cx, sz * sy * cx - cz * sx],
    [-sy, cy * sx, cy * cx],
  ];
}

const rotAbs = (rot?: Vec3 | null): number[][] => rotSigned(rot).map((r) => r.map(Math.abs));

function localAABB(d: DecodedRow): [Vec3, Vec3] | null {
  if (d.k === "c" || d.k === "w" || d.k === "e" || d.k === "f") {
    const s = d.size as Vec3;
    const h: Vec3 = [Math.abs(s[0]) / 2, Math.abs(s[1]) / 2, Math.abs(s[2]) / 2];
    return [[-h[0], -h[1], -h[2]], h];
  }
  if (d.k === "p" || d.k === "t") {
    const r = Math.abs(d.r ?? 0);
    const hh = Math.abs((d.k === "p" ? d.h : d.len) ?? 0) / 2;
    return [[-r, -hh, -r], [r, hh, r]];
  }
  return null; // 旋成体单独处理
}

export interface RowBox { lo: Vec3; hi: Vec3 }

/** 扫掠半径归一：数字 / 数字数组 / [rx,ry][] 三种写法都化成单值半径（取该站最大绝对值）。 */
function radiiOf(value: unknown): number[] {
  if (typeof value === "number") return [Math.abs(value)];
  if (!Array.isArray(value)) return [0];
  return value.map((v) => {
    if (typeof v === "number") return Math.abs(v);
    if (Array.isArray(v)) return Math.max(Math.abs(Number(v[0] ?? 0)), Math.abs(Number(v[1] ?? 0)));
    return 0;
  });
}

/** 局部盒 → 世界盒（8 角旋转 + 平移）；结构型 kind 共用。 */
function boxToWorld(lo: Vec3, hi: Vec3, pos: Vec3, rot?: Vec3 | null): RowBox {
  const R = rotSigned(rot);
  const outLo: Vec3 = [Infinity, Infinity, Infinity];
  const outHi: Vec3 = [-Infinity, -Infinity, -Infinity];
  for (const x of [lo[0], hi[0]]) for (const y of [lo[1], hi[1]]) for (const z of [lo[2], hi[2]]) {
    const w = [0, 1, 2].map((a) => pos[a] + R[a][0] * x + R[a][1] * y + R[a][2] * z);
    for (let a = 0; a < 3; a += 1) { outLo[a] = Math.min(outLo[a], w[a]); outHi[a] = Math.max(outHi[a], w[a]); }
  }
  return { lo: outLo, hi: outHi };
}

function asVec3(value: unknown): Vec3 | null {
  if (!Array.isArray(value) || value.length < 3) return null;
  const [a, b, c] = value as unknown[];
  return typeof a === "number" && typeof b === "number" && typeof c === "number" ? [a, b, c] : null;
}

/** 递归收集结构里的数字（solidSet 包围盒近似用）。 */
function collectNumbers(value: unknown, out: number[], depth = 0): void {
  if (depth > 8) return;
  if (typeof value === "number" && Number.isFinite(value)) { out.push(value); return; }
  if (Array.isArray(value)) { for (const item of value) collectNumbers(item, out, depth + 1); return; }
  if (value && typeof value === "object") {
    for (const key of ["pos", "size", "z", "radius", "length", "profile", "sections", "points", "center", "radii", "rot"]) {
      const item = (value as Record<string, unknown>)[key];
      if (item !== undefined) collectNumbers(item, out, depth + 1);
    }
  }
}

/** 单行包围盒；旋成体用剖面点求局部盒再转 8 个角，其余用 |R|·半尺寸 */
export function rowAABB(d: DecodedRow): RowBox | null {
  if (d.k === "n") {
    const spine = d.spine ?? [];
    if (spine.length < 2) return null;
    const sections = Array.isArray(d.sections) ? (d.sections as Array<Record<string, unknown>>) : [];
    const rmax = Math.max(0, ...sections.map((s) => (typeof s?.r === "number" ? Math.abs(s.r) : 0)));
    const lo: Vec3 = [Math.min(...spine.map((p) => p[0])) - rmax, Math.min(...spine.map((p) => p[1])) - rmax, Math.min(...spine.map((p) => p[2])) - rmax];
    const hi: Vec3 = [Math.max(...spine.map((p) => p[0])) + rmax, Math.max(...spine.map((p) => p[1])) + rmax, Math.max(...spine.map((p) => p[2])) + rmax];
    return boxToWorld(lo, hi, d.pos, d.rot);
  }
  if (d.k === "r") {
    const f = d.from ?? [0, 0, 0];
    const hx = Math.abs(d.spread ?? 0) / 2 + Math.abs(d.width ?? 0) / 2;
    const hz = Math.abs(d.width ?? 0) / 2 + Math.abs(d.depth ?? 0) + Math.abs(d.bend ?? 0) + Math.abs(d.thick ?? 0);
    const lo: Vec3 = [f[0] - hx, f[1] - Math.abs(d.length ?? 0), f[2] - hz];
    const hi: Vec3 = [f[0] + hx, f[1], f[2] + hz];
    return boxToWorld(lo, hi, d.pos, d.rot);
  }
  if (d.k === "q") {
    const loops = Array.isArray(d.loops) ? (d.loops as Array<Record<string, unknown>>) : [];
    if (!loops.length) return null;
    const lo: Vec3 = [Infinity, Infinity, Infinity];
    const hi: Vec3 = [-Infinity, -Infinity, -Infinity];
    for (const loop of loops) {
      const c = asVec3(loop?.center) ?? [0, 0, 0];
      const radii = Array.isArray(loop?.radii) ? (loop.radii as number[]) : [0];
      const r = Math.max(0, ...radii.map((v) => Math.abs(Number(v) || 0)));
      for (let a = 0; a < 3; a += 1) { lo[a] = Math.min(lo[a], c[a] - r); hi[a] = Math.max(hi[a], c[a] + r); }
    }
    return boxToWorld(lo, hi, d.pos, d.rot);
  }
  if (d.k === "h") {
    const curves = Array.isArray(d.curves) ? (d.curves as Array<Record<string, unknown>>) : [];
    const lo: Vec3 = [Infinity, Infinity, Infinity];
    const hi: Vec3 = [-Infinity, -Infinity, -Infinity];
    for (const curve of curves) {
      const points = Array.isArray(curve?.points) ? (curve.points as unknown[]) : [];
      for (const raw of points) {
        const p = asVec3(raw);
        if (!p) continue;
        for (let a = 0; a < 3; a += 1) { lo[a] = Math.min(lo[a], p[a]); hi[a] = Math.max(hi[a], p[a]); }
      }
    }
    if (!Number.isFinite(lo[0])) return null;
    return boxToWorld(lo, hi, d.pos, d.rot);
  }
  if (d.k === "g") {
    const map = d.map && typeof d.map === "object" ? (d.map as Record<string, unknown>) : {};
    const stations = Array.isArray(map.stations) ? (map.stations as Array<Record<string, unknown>>) : [];
    const lo: Vec3 = [Infinity, Infinity, Infinity];
    const hi: Vec3 = [-Infinity, -Infinity, -Infinity];
    for (const st of stations) {
      const points = Array.isArray(st?.points) ? (st.points as unknown[]) : null;
      if (points) {
        for (const raw of points) {
          const p = asVec3(raw); if (!p) continue;
          for (let a = 0; a < 3; a += 1) { lo[a] = Math.min(lo[a], p[a]); hi[a] = Math.max(hi[a], p[a]); }
        }
        continue;
      }
      const c = asVec3(st?.center) ?? [0, 0, 0];
      const radii = Array.isArray(st?.radii) ? (st.radii as number[]) : [0, 0];
      const rx = Math.abs(Number(radii[0]) || 0); const rz = Math.abs(Number(radii[1]) || 0);
      lo[0] = Math.min(lo[0], c[0] - rx); hi[0] = Math.max(hi[0], c[0] + rx);
      lo[1] = Math.min(lo[1], c[1]); hi[1] = Math.max(hi[1], c[1]);
      lo[2] = Math.min(lo[2], c[2] - rz); hi[2] = Math.max(hi[2], c[2] + rz);
    }
    if (!Number.isFinite(lo[0])) return null;
    return boxToWorld(lo, hi, d.pos, d.rot);
  }
  if (d.k === "z") {
    const raw: number[] = [];
    collectNumbers(d.parts, raw);
    collectNumbers(d.buckets, raw);
    if (!raw.length) return null;
    const lo: Vec3 = [Math.min(...raw), Math.min(...raw), Math.min(...raw)];
    const hi: Vec3 = [Math.max(...raw), Math.max(...raw), Math.max(...raw)];
    return boxToWorld(lo, hi, d.pos, d.rot);
  }
  if (d.k === "x") {
    const outline = d.outline ?? [];
    if (!outline.length) return null;
    // P1-1 profileSweep：带 path 时几何沿路径铺开，包围盒取 path 点集外扩「截面半宽 × 最大缩放」。
    const extra = (d.extra ?? null) as { path?: unknown; scale?: unknown } | null;
    const path = Array.isArray(extra?.path) ? (extra!.path as Vec3[]) : null;
    if (path && path.length >= 2) {
      const half = Math.max(...outline.map((p) => Math.max(Math.abs(p[0]), Math.abs(p[1]))));
      const scales = Array.isArray(extra?.scale) ? (extra!.scale as [number, number][]).map((e) => Math.abs(Number(e?.[1]) || 0)) : [];
      const r = half * Math.max(1, ...scales);
      const lo: Vec3 = [
        Math.min(...path.map((p) => p[0])) - r,
        Math.min(...path.map((p) => p[1])) - r,
        Math.min(...path.map((p) => p[2])) - r,
      ];
      const hi: Vec3 = [
        Math.max(...path.map((p) => p[0])) + r,
        Math.max(...path.map((p) => p[1])) + r,
        Math.max(...path.map((p) => p[2])) + r,
      ];
      return boxToWorld(lo, hi, d.pos, d.rot);
    }
    const lo: Vec3 = [
      Math.min(...outline.map((p) => p[0])),
      Math.min(...outline.map((p) => p[1])),
      0,
    ];
    const hi: Vec3 = [
      Math.max(...outline.map((p) => p[0])),
      Math.max(...outline.map((p) => p[1])),
      Math.abs(d.depth ?? 0),
    ];
    const R = rotSigned(d.rot);
    const outLo: Vec3 = [Infinity, Infinity, Infinity];
    const outHi: Vec3 = [-Infinity, -Infinity, -Infinity];
    for (const x of [lo[0], hi[0]]) for (const y of [lo[1], hi[1]]) for (const z of [lo[2], hi[2]]) {
      const w = [0, 1, 2].map((a) => d.pos[a] + R[a][0] * x + R[a][1] * y + R[a][2] * z);
      for (let a = 0; a < 3; a += 1) { outLo[a] = Math.min(outLo[a], w[a]); outHi[a] = Math.max(outHi[a], w[a]); }
    }
    return { lo: outLo, hi: outHi };
  }
  if (d.k === "s") {
    const spine = d.spine ?? [];
    if (spine.length < 2) return null;
    const radii: number[] = d.radii === undefined ? [0] : radiiOf(d.radii as unknown);
    const rmax = Math.max(0, ...radii);
    const lo: Vec3 = [
      Math.min(...spine.map((p) => p[0])) - rmax,
      Math.min(...spine.map((p) => p[1])) - rmax,
      Math.min(...spine.map((p) => p[2])) - rmax,
    ];
    const hi: Vec3 = [
      Math.max(...spine.map((p) => p[0])) + rmax,
      Math.max(...spine.map((p) => p[1])) + rmax,
      Math.max(...spine.map((p) => p[2])) + rmax,
    ];
    const R = rotSigned(d.rot);
    const outLo: Vec3 = [Infinity, Infinity, Infinity];
    const outHi: Vec3 = [-Infinity, -Infinity, -Infinity];
    for (const x of [lo[0], hi[0]]) for (const y of [lo[1], hi[1]]) for (const z of [lo[2], hi[2]]) {
      const w = [0, 1, 2].map((a) => d.pos[a] + R[a][0] * x + R[a][1] * y + R[a][2] * z);
      for (let a = 0; a < 3; a += 1) { outLo[a] = Math.min(outLo[a], w[a]); outHi[a] = Math.max(outHi[a], w[a]); }
    }
    return { lo: outLo, hi: outHi };
  }
  if (d.k === "l") {
    const prof = d.profile ?? [];
    if (!prof.length) return null;
    const rmax = Math.max(...prof.map((p) => Math.abs(p[0])));
    const lo: Vec3 = [-rmax, Math.min(...prof.map((p) => p[1])), -rmax];
    const hi: Vec3 = [rmax, Math.max(...prof.map((p) => p[1])), rmax];
    const R = rotSigned(d.rot);
    const outLo: Vec3 = [Infinity, Infinity, Infinity];
    const outHi: Vec3 = [-Infinity, -Infinity, -Infinity];
    for (const x of [lo[0], hi[0]]) for (const y of [lo[1], hi[1]]) for (const z of [lo[2], hi[2]]) {
      const w = [0, 1, 2].map((a) => d.pos[a] + R[a][0] * x + R[a][1] * y + R[a][2] * z);
      for (let a = 0; a < 3; a += 1) { outLo[a] = Math.min(outLo[a], w[a]); outHi[a] = Math.max(outHi[a], w[a]); }
    }
    return { lo: outLo, hi: outHi };
  }
  const loc = localAABB(d);
  if (!loc) return null;
  const R = rotAbs(d.rot);
  const ext: Vec3 = [0, 1, 2].map((a) => R[a][0] * loc[1][0] + R[a][1] * loc[1][1] + R[a][2] * loc[1][2]) as Vec3;
  return {
    lo: [d.pos[0] - ext[0], d.pos[1] - ext[1], d.pos[2] - ext[2]],
    hi: [d.pos[0] + ext[0], d.pos[1] + ext[1], d.pos[2] + ext[2]],
  };
}

export interface RecipeAABB {
  span: number;
  height: number;
  width: number;
  lo: Vec3;
  hi: Vec3;
  unsupported: number;
}

export function recipeAABB(parts: Array<Array<number | string | object | null>>): RecipeAABB {
  const lo: Vec3 = [Infinity, Infinity, Infinity];
  const hi: Vec3 = [-Infinity, -Infinity, -Infinity];
  let unsupported = 0;
  for (const row of parts) {
    const box = rowAABB(decodeRow(row));
    if (!box) { unsupported += 1; continue; }
    for (let a = 0; a < 3; a += 1) { lo[a] = Math.min(lo[a], box.lo[a]); hi[a] = Math.max(hi[a], box.hi[a]); }
  }
  if (!Number.isFinite(lo[0])) return { span: 0, height: 0, width: 0, lo, hi, unsupported };
  return { span: hi[0] - lo[0], height: hi[1] - lo[1], width: hi[2] - lo[2], lo, hi, unsupported };
}

/** 圆角是否被 toRow 夹到 min(size)·0.2 */
export function isClampedBevel(d: DecodedRow): boolean {
  if (d.k !== "c" && d.k !== "w" && d.k !== "f") return false;
  if (d.bevel === undefined || !d.size) return false;
  const minSide = Math.min(...d.size.map(Math.abs));
  const cap = Math.round(minSide * 0.2 * 10000) / 10000;
  const nominal = d.k === "w" ? 0.008 : d.k === "f" ? 0.02 : 0.012;
  return Math.abs(d.bevel - cap) <= 1e-9 && Math.abs(d.bevel - nominal) > 1e-9;
}



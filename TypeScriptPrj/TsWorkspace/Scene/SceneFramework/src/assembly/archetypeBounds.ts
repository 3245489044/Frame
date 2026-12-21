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
    const rest = row.slice(o + 4);
    d.rot = (rest.find((x) => Array.isArray(x) && (x as unknown[]).length === 3) as Vec3) ?? null;
    d.extra = (rest.find((x) => x && typeof x === "object" && !Array.isArray(x)) as Record<string, unknown>) ?? null;
    return d;
  }
  if (k === "p") {
    d.pos = row[1] as Vec3; d.r = row[2] as number; d.h = row[3] as number; d.mi = row[4] as number;
    d.seg = row[5] as number; d.fil = row[6] as number; d.rot = (row[7] as Vec3) ?? null;
    return d;
  }
  if (k === "t") {
    // ["t", pos, r, len, mi, seg, fil, rot?] —— 第 6 槽是端部圆角 fil（builder pipe.fillet 消费）。
    d.pos = row[1] as Vec3; d.r = row[2] as number; d.len = row[3] as number; d.mi = row[4] as number;
    d.seg = row[5] as number; d.fil = row[6] as number; d.rot = (row[7] as Vec3) ?? null;
    return d;
  }
  if (k === "l") {
    d.pos = row[1] as Vec3; d.profile = row[2] as [number, number][]; d.mi = row[3] as number;
    d.seg = row[4] as number; d.refine = row[5] as number; d.thick = row[6] as number; d.rot = (row[7] as Vec3) ?? null;
    return d;
  }
  if (k === "x") {
    // ["x", pos, outline, mi, depth, bevel, rot?]
    d.pos = row[1] as Vec3; d.outline = row[2] as [number, number][]; d.mi = row[3] as number;
    d.depth = row[4] as number; d.bevel = row[5] as number; d.rot = (row[6] as Vec3) ?? null;
    return d;
  }
  if (k === "s") {
    // ["s", pos, spine, radii, mi, sides, refine, thick, rot?]
    d.pos = (row[1] as Vec3) ?? [0, 0, 0]; d.spine = row[2] as Vec3[]; d.radii = row[3] as number | number[];
    d.mi = row[4] as number; d.sides = row[5] as number; d.refine = row[6] as number;
    d.thick = row[7] as number; d.rot = (row[8] as Vec3) ?? null;
    return d;
  }
  if (k === "e") {
    d.pos = row[1] as Vec3; d.size = row[2] as Vec3; d.mi = row[3] as number;
    d.seg = row[4] as number; d.rings = row[5] as number; d.rot = (row[6] as Vec3) ?? null;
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
  if (d.k === "c" || d.k === "w" || d.k === "e") {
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

/** 单行包围盒；旋成体用剖面点求局部盒再转 8 个角，其余用 |R|·半尺寸 */
export function rowAABB(d: DecodedRow): RowBox | null {
  if (d.k === "x") {
    const outline = d.outline ?? [];
    if (!outline.length) return null;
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
  if (d.k !== "c" && d.k !== "w") return false;
  if (d.bevel === undefined || !d.size) return false;
  const minSide = Math.min(...d.size.map(Math.abs));
  const cap = Math.round(minSide * 0.2 * 10000) / 10000;
  const nominal = d.k === "w" ? 0.008 : 0.012;
  return Math.abs(d.bevel - cap) <= 1e-9 && Math.abs(d.bevel - nominal) > 1e-9;
}



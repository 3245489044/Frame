/**
 * 运行时反推：给同一族的若干样品配方，就地推出参数化模型（不读任何预生成表）。
 *
 * 做的事：
 *   1. 量取样品包围盒 → 得到 span/height/width 三个尺寸参数的口径；
 *   2. 逐行逐单元把这些数字拟合成尺寸参数的仿射组合（退化维度自动回退）；
 *   3. 材质按行归类：恒定写键名，随样品变化则升成配色槽；
 *   4. 圆角按「名义值 + 运行时钳制」反解，不在被钳过的数字上拟合。
 *
 * 误差判据：用同一套 double 运算回算，逐件 r4 必须与样品完全相等；否则该组不登记。
 */
import { MATERIALS, r4, toRow } from "./archetypeRuntime.js";
import { decodeRow, recipeAABB } from "./archetypeBounds.js";
import { rowExtraFields } from "./rowSchema.js";
import type { CompactRecipe, ParamDecl, ParamValues, PartSpec, PropGroup, Vec3 } from "./archetypeRuntime.js";
import type { DecodedRow } from "./archetypeBounds.js";
import { uniqueSorted } from "../core/collection.js";

export interface CellExpr {
  /** 参与运算的参数名 */
  v: string[];
  /** 对应系数 */
  c: number[];
  /** 常数项 */
  k: number;
}

export interface InferredGroup {
  group: string;
  propGroup: PropGroup;
  /** 每个样品的重建参数（尺寸＝包围盒四位量化，配色＝该样品实际用的材质键） */
  samples: ParamValues[];
}

const KEY_BY_ID = new Map<string, string>(
  Object.entries(MATERIALS).map(([key, def]) => [def.id, key]),
);

const NOMINAL_BEVEL = [0.02, 0.015, 0.012, 0.01, 0.008, 0.006, 0.005, 0.004, 0.003, 0.002, 0.001];


function solve(A: number[][], ys: number[]): number[] | null {
  const n = A[0].length;
  const M = Array.from({ length: n }, () => new Array<number>(n).fill(0));
  const b = new Array<number>(n).fill(0);
  for (let i = 0; i < A.length; i += 1) {
    for (let u = 0; u < n; u += 1) {
      for (let v = 0; v < n; v += 1) M[u][v] += A[i][u] * A[i][v];
      b[u] += A[i][u] * ys[i];
    }
  }
  const aug = M.map((row, u) => [...row, b[u]]);
  for (let u = 0; u < n; u += 1) {
    let piv = u;
    for (let v = u + 1; v < n; v += 1) if (Math.abs(aug[v][u]) > Math.abs(aug[piv][u])) piv = v;
    if (Math.abs(aug[piv][u]) < 1e-12) return null;
    [aug[u], aug[piv]] = [aug[piv], aug[u]];
    for (let v = 0; v < n; v += 1) {
      if (v === u) continue;
      const f = aug[v][u] / aug[u][u];
      for (let w = u; w < n + 1; w += 1) aug[v][w] -= f * aug[u][w];
    }
  }
  return aug.map((row, u) => row[n] / row[u]);
}

const evalCell = (cell: CellExpr, params: ParamValues): number => {
  let sum = cell.k;
  for (let i = 0; i < cell.c.length; i += 1) sum += cell.c[i] * (params[cell.v[i]] as number);
  return sum === 0 ? 0 : sum;
};

/** 结构型 kind：解码槽 → PartSpec 字段名（模板内的数值叶展平成 `st.<field>...` 单元）。 */
const STRUCT_FIELDS: Record<string, readonly string[]> = {
  n: ["sections"],
  q: ["loops", "bands"],
  h: ["curves", "patches", "bands"],
  g: ["map", "holes", "uLines", "vLines"],
  z: ["buckets", "parts", "ao"],
};

/** 把结构模板里的有限数叶展平成 cell 路径（数组/对象逐层下钻，非数叶不进 cell 由模板保底）。 */
function flattenNumbers(path: string, value: unknown, out: Record<string, number>): void {
  if (typeof value === "number") { if (Number.isFinite(value)) out[path] = value; return; }
  if (Array.isArray(value)) { value.forEach((item, i) => flattenNumbers(`${path}[${i}]`, item, out)); return; }
  if (value && typeof value === "object") {
    for (const [key, item] of Object.entries(value as Record<string, unknown>)) flattenNumbers(`${path}.${key}`, item, out);
  }
}

/** 反解：按模板骨架逐叶求值，还原结构对象（字符串/布尔等非数叶原样保留）。 */
function unflattenNumbers(path: string, template: unknown, cells: Record<string, CellExpr>, p: ParamValues): unknown {
  if (typeof template === "number") {
    const cell = cells[path];
    return cell ? evalCell(cell, p) : template;
  }
  if (Array.isArray(template)) return template.map((item, i) => unflattenNumbers(`${path}[${i}]`, item, cells, p));
  if (template && typeof template === "object") {
    const out: Record<string, unknown> = {};
    for (const [key, item] of Object.entries(template as Record<string, unknown>)) {
      out[key] = unflattenNumbers(`${path}.${key}`, item, cells, p);
    }
    return out;
  }
  return template;
}

const cellsOf = (d: DecodedRow): Record<string, number> => {
  const c: Record<string, number> = { px: d.pos[0], py: d.pos[1], pz: d.pos[2] };
  if (d.k === "c" || d.k === "w" || d.k === "e" || d.k === "f") {
    const s = d.size as Vec3;
    c.sx = s[0]; c.sy = s[1]; c.sz = s[2];
  }
  if (d.k === "n") c.thick = d.thick as number;
  if (d.k === "q" || d.k === "h") c.thick = d.thick as number;
  if (d.k === "g") { c.thick = d.thick as number; c.nu = d.nu as number; c.nv = d.nv as number; }
  if (d.k === "z") c.crease = d.crease as number;
  if (d.k === "r") {
    const f = d.from ?? [0, 0, 0];
    c.fx = f[0]; c.fy = f[1]; c.fz = f[2];
    c.count = d.count as number; c.length = d.length as number; c.spread = d.spread as number;
    c.depth = d.depth as number; c.width = d.width as number; c.widthEnd = d.widthEnd as number;
    c.thick = d.thick as number; c.bend = d.bend as number;
    c.waveCycles = d.waveCycles as number; c.waveAmplitude = d.waveAmplitude as number;
    c.stations = d.stations as number;
  }
  const structFields = STRUCT_FIELDS[d.k];
  if (structFields) {
    const raw = d as unknown as Record<string, unknown>;
    for (const field of structFields) flattenNumbers(`st.${field}`, raw[field], c);
  }
  if (d.k === "p") { c.r = d.r as number; c.h = d.h as number; c.fil = d.fil as number; }
  if (d.k === "t") { c.r = d.r as number; c.len = d.len as number; c.fil = d.fil as number; }
  if (d.k === "l") {
    (d.profile ?? []).forEach((pt, i) => { c[`pf${i}x`] = pt[0]; c[`pf${i}y`] = pt[1]; });
    c.thick = d.thick as number;
  }
  if (d.k === "x") {
    (d.outline ?? []).forEach((pt, i) => { c[`ox${i}`] = pt[0]; c[`oy${i}`] = pt[1]; });
    c.dp = d.depth as number;
    c.bv = d.bevel as number;
  }
  if (d.k === "s" || d.k === "n") {
    (d.spine ?? []).forEach((pt, i) => { c[`spx${i}`] = pt[0]; c[`spy${i}`] = pt[1]; c[`spz${i}`] = pt[2]; });
  }
  if (d.k === "s") {
    const rd = d.radii;
    if (Array.isArray(rd)) {
      if (Array.isArray(rd[0])) (rd as unknown as [number, number][]).forEach((pair, i) => { c[`rd${i}a`] = pair[0]; c[`rd${i}b`] = pair[1]; });
      else (rd as number[]).forEach((v, i) => { c[`rd${i}`] = v; });
    } else if (typeof rd === "number") c.rd = rd;
  }
  if (d.rot) { c.rot0 = d.rot[0]; c.rot1 = d.rot[1]; c.rot2 = d.rot[2]; }
  if (d.extra && typeof d.extra.bl === "number") c.bl = d.extra.bl as number;
  return c;
};

interface RowPlan {
  kind: string;
  cells: Record<string, CellExpr>;
  mat: string;
  seg?: number;
  rings?: number;
  refine?: number;
  sides?: number;
  bs?: number;
  bevel?: number;
  /** 比例圆角（与 bevel 互斥）：重建时按尺寸还原半径 */
  ratio?: number;
  /** 逐行尾槽里与几何无关的常量（RowPlan.extra 字典）：键集由 ROW_EXTRA_SCHEMA 定义，各样品逐键一致才带得动 */
  extra?: Record<string, unknown>;
  /** 结构型 kind 的结构模板（PartSpec 字段名 → 解码槽样本），数值叶由 `st.<field>...` cell 还原 */
  struct?: Record<string, unknown>;
}

function materialKeys(recipe: CompactRecipe): string[] | null {
  const out: string[] = [];
  for (const m of recipe.materials) {
    const key = KEY_BY_ID.get(m[0]);
    if (!key) return null;
    out.push(key);
  }
  return out;
}

export function inferGroup(group: string, samples: CompactRecipe[]): InferredGroup | null {
  if (!samples.length) return null;
  if (samples.some((s) => !s.parts || !s.parts.length)) return null;

  const decs = samples.map((s) => s.parts.map(decodeRow));
  const nRows = decs[0].length;
  if (decs.some((rows) => rows.length !== nRows)) return null;
  const kindSig = decs[0].map((d) => d.k).join("|");
  if (decs.some((rows) => rows.map((d) => d.k).join("|") !== kindSig)) return null;

  const keys = samples.map(materialKeys);
  if (keys.some((k) => k === null)) return null;
  const mats = keys as string[][];

  const dims = samples.map((s) => {
    const d = recipeAABB(s.parts);
    return { span: r4(d.span), height: r4(d.height), width: r4(d.width), unsupported: d.unsupported };
  });
  if (dims.some((d) => !Number.isFinite(d.span) || d.span === 0 || d.unsupported > 0)) return null;
  const spread = (k: "span" | "height" | "width") => Math.max(...dims.map((d) => d[k])) - Math.min(...dims.map((d) => d[k]));
  const varyingDims = (["span", "height", "width"] as const).filter((k) => spread(k) > 1e-6);
  if (!varyingDims.length) return null;

  // 每行材质：恒定 or 槽位
  const rowMats = Array.from({ length: nRows }, (_, ri) => samples.map((_, si) => mats[si][decs[si][ri].mi as number]));
  const slotOf = new Array<number>(nRows).fill(-1);
  const slotSigs: string[] = [];
  for (let ri = 0; ri < nRows; ri += 1) {
    if (rowMats[ri][0] === undefined) { slotOf[ri] = -1; continue; } // solidSet 无行级材质槽，材质在 buckets 里
    const sig = rowMats[ri].join(",");
    if (rowMats[ri].every((x) => x === rowMats[ri][0])) continue;
    let slot = slotSigs.indexOf(sig);
    if (slot < 0) { slotSigs.push(sig); slot = slotSigs.length - 1; }
    slotOf[ri] = slot;
  }

  // 圆角：**比例优先**。同一行的 bevel/minSide 在各样品间恒定，说明它是比例圆角——
  // 反解成 br，重建时由 resolveBevel 按尺寸还原；否则退回"名义绝对值 + 钳制"的老口径。
  // 这条分支是"形状随尺寸缩放"能进反推的唯一入口：旧口径要求一个绝对值吃遍所有尺寸档，
  // 于是同族 0.6 m / 1.5 m 只能二选一。
  const bevelPlan = new Array<number | undefined>(nRows).fill(undefined);
  const ratioPlan = new Array<number | undefined>(nRows).fill(undefined);
  for (let ri = 0; ri < nRows; ri += 1) {
    const d0 = decs[0][ri];
    if (d0.k !== "c" && d0.k !== "w" && d0.k !== "f") continue;
    const ds = decs.map((rows) => rows[ri]);
    const minOf = (d: DecodedRow): number => Math.min(...(d.size as Vec3).map(Math.abs));
    const ratios = ds.map((d) => (d.bevel as number) / minOf(d));
    const r0 = r4(ratios[0]);
    if (
      r0 > 0 &&
      ratios.every((r) => r4(r) === r0) &&
      ds.every((d) => r4(Math.min(r0 * minOf(d), minOf(d) * 0.2)) === d.bevel)
    ) {
      ratioPlan[ri] = r0;
      continue;
    }
    const cands = [...new Set([...ds.map((d) => d.bevel as number), ...NOMINAL_BEVEL])];
    const pick = cands.find((b) => ds.every((d) => {
      const cap = Math.min(b, Math.min(...(d.size as Vec3).map(Math.abs)) * 0.2);
      return r4(cap) === d.bevel;
    }));
    if (pick === undefined) return null;
    bevelPlan[ri] = pick;
  }

  const plans: RowPlan[] = [];
  const usedDims = new Set<string>();
  for (let ri = 0; ri < nRows; ri += 1) {
    const d0 = decs[0][ri];
    const consts = ["seg", "rings", "refine", "sides"] as const;
    for (const f of consts) {
      const v0 = d0[f];
      if (decs.some((rows) => rows[ri][f] !== v0)) {
        if (v0 !== undefined) return null;
      }
    }
    const bs0 = d0.extra && typeof d0.extra.bs === "number" ? (d0.extra.bs as number) : undefined;
    if (decs.some((rows) => {
      const e = rows[ri].extra;
      return (e && typeof e.bs === "number" ? e.bs : undefined) !== bs0;
    })) return null;

    // 尾槽其余字段（`bl` / `w` …）：只允许比 bs 多出来的常量，各样品逐字段一致才保留
    const restOf = (e: Record<string, unknown> | null | undefined): Record<string, unknown> => {
      const out: Record<string, unknown> = {};
      for (const [k, v] of Object.entries(e ?? {})) if (k !== "bs") out[k] = v;
      return out;
    };
    const rest0 = restOf(d0.extra);
    const restSig = JSON.stringify(rest0);
    if (decs.some((rows) => JSON.stringify(restOf(rows[ri].extra)) !== restSig)) return null;

    const cells = decs.map((rows) => cellsOf(rows[ri]));
    const out: Record<string, CellExpr> = {};
    for (const key of Object.keys(cells[0])) {
      const ys = cells.map((c) => c[key]);
      if (ys.some((y) => y === undefined || Number.isNaN(y))) return null;
      if (ys.every((y) => y === ys[0])) { out[key] = { v: [], c: [], k: ys[0] }; continue; }

      let cols = [...varyingDims] as string[];
      let solved: CellExpr | null = null;
      while (cols.length >= 0) {
        const A = dims.map((d) => [...cols.map((k) => d[k as "span" | "height" | "width"]), 1]);
        const coef = solve(A, ys);
        if (coef) {
          const cand: CellExpr = { v: cols, c: coef.slice(0, cols.length), k: coef[coef.length - 1] };
          let exact = true;
          for (let i = 0; i < ys.length; i += 1) {
            if (r4(evalCell(cand, { ...dims[i] })) !== r4(ys[i])) { exact = false; break; }
          }
          if (exact) { solved = cand; break; }
        }
        if (cols.length === 0) break;
        cols = cols.slice(0, -1);
      }
      if (!solved) return null;
      for (const name of solved.v) usedDims.add(name);
      out[key] = solved;
    }

    const kind = d0.k;
    const slot = slotOf[ri];
    const structFields = STRUCT_FIELDS[kind];
    let struct: Record<string, unknown> | undefined;
    if (structFields) {
      const raw0 = d0 as unknown as Record<string, unknown>;
      const tpl: Record<string, unknown> = {};
      for (const field of structFields) if (raw0[field] !== undefined) tpl[field] = raw0[field];
      if (Object.keys(tpl).length > 0) struct = tpl;
    }
    plans.push({
      kind,
      cells: out,
      mat: slot >= 0 ? `$${slot === 0 ? "palette" : `palette${slot}`}` : (rowMats[ri][0] ?? ""),
      seg: d0.seg,
      rings: d0.rings,
      refine: d0.refine,
      sides: d0.sides,
      bs: bs0,
      bevel: bevelPlan[ri],
      ratio: ratioPlan[ri],
      ...(Object.keys(rest0).length > 0 ? { extra: rest0 } : {}),
      ...(struct ? { struct } : {}),
    });
  }

  if (!usedDims.size) return null;

  const params: ParamDecl[] = [...usedDims].map((name) => {
    const idx = name as "span" | "height" | "width";
    const lo = Math.min(...dims.map((d) => d[idx]));
    const hi = Math.max(...dims.map((d) => d[idx]));
    return {
      name,
      type: "number" as const,
      min: r4(Math.max(0.01, Math.min(lo * 0.45, lo - 0.001))),
      max: r4(Math.max(hi * 2.2, hi + 0.001)),
      default: r4(dims[0][idx]),
      unit: "m",
      zh: name === "span" ? "长" : name === "height" ? "高" : "宽",
    };
  });
  slotSigs.forEach((sig, i) => {
    const values = uniqueSorted(sig.split(","));
    params.push({
      name: i === 0 ? "palette" : `palette${i}`,
      type: "enum",
      values,
      default: sig.split(",")[0],
      zh: "配色",
    });
  });

  const budget0 = samples[0].budget;
  const coverage = Array.isArray(budget0) ? budget0[2] : budget0.preview?.minCoverage ?? 0;
  const views = Array.isArray(budget0) ? undefined : budget0.preview?.views;

  const build = (p: ParamValues): PartSpec[] => plans.map((row) => {
    const spec: PartSpec = {
      k: row.kind as PartSpec["k"],
      pos: [evalCell(row.cells.px, p), evalCell(row.cells.py, p), evalCell(row.cells.pz, p)],
      mat: row.mat ? (row.mat.startsWith("$") ? String(p[row.mat.slice(1)]) : row.mat) : "",
    };
    if (row.cells.sx) spec.size = [evalCell(row.cells.sx, p), evalCell(row.cells.sy, p), evalCell(row.cells.sz, p)];
    if (row.ratio !== undefined) spec.br = row.ratio;
    else if (row.bevel !== undefined) spec.bevel = row.bevel;
    if (row.cells.r) spec.r = evalCell(row.cells.r, p);
    if (row.cells.h) spec.h = evalCell(row.cells.h, p);
    if (row.cells.len) spec.len = evalCell(row.cells.len, p);
    if (row.cells.thick) spec.thick = evalCell(row.cells.thick, p);
    if (row.cells.fil) spec.fil = evalCell(row.cells.fil, p);
    if (row.cells.bl) spec.bl = evalCell(row.cells.bl, p);
    if (row.cells.nu) spec.nu = evalCell(row.cells.nu, p);
    if (row.cells.nv) spec.nv = evalCell(row.cells.nv, p);
    if (row.cells.crease) spec.crease = evalCell(row.cells.crease, p);
    if (row.kind === "r") {
      spec.from = [evalCell(row.cells.fx, p), evalCell(row.cells.fy, p), evalCell(row.cells.fz, p)];
      spec.count = evalCell(row.cells.count, p);
      spec.length = evalCell(row.cells.length, p);
      spec.spread = evalCell(row.cells.spread, p);
      spec.depth = evalCell(row.cells.depth, p);
      spec.width = evalCell(row.cells.width, p);
      spec.widthEnd = evalCell(row.cells.widthEnd, p);
      spec.bend = evalCell(row.cells.bend, p);
      spec.waveCycles = evalCell(row.cells.waveCycles, p);
      spec.waveAmplitude = evalCell(row.cells.waveAmplitude, p);
      spec.stations = evalCell(row.cells.stations, p);
    }
    if (row.sides !== undefined && spec.sides === undefined) spec.sides = row.sides;
    if (row.seg !== undefined) spec.seg = row.seg;
    if (row.rings !== undefined) spec.rings = row.rings;
    if (row.refine !== undefined) spec.refine = row.refine;
    if (row.bs !== undefined) spec.bs = row.bs;
    if (row.extra) {
      // 行尾 extra 字典 → PartSpec 字段：键名/字段名/参数名唯一真源是 ROW_EXTRA_SCHEMA（bs 已由 row.bs 单独承接）。
      const specAny = spec as unknown as Record<string, unknown>;
      for (const field of rowExtraFields(row.kind)) {
        if (field.field === "bs") continue;
        if (row.extra[field.key] !== undefined) specAny[field.field] = row.extra[field.key];
      }
    }
    if (row.cells.rot0) spec.rot = [evalCell(row.cells.rot0, p), evalCell(row.cells.rot1, p), evalCell(row.cells.rot2, p)];
    if (row.cells.pf0x) {
      const prof: [number, number][] = [];
      for (let i = 0; row.cells[`pf${i}x`]; i += 1) prof.push([evalCell(row.cells[`pf${i}x`], p), evalCell(row.cells[`pf${i}y`], p)]);
      spec.profile = prof;
    }
    if (row.cells.ox0) {
      const outline: [number, number][] = [];
      for (let i = 0; row.cells[`ox${i}`]; i += 1) outline.push([evalCell(row.cells[`ox${i}`], p), evalCell(row.cells[`oy${i}`], p)]);
      spec.outline = outline;
      if (row.cells.dp) spec.depth = evalCell(row.cells.dp, p);
      if (row.cells.bv) spec.bevel = evalCell(row.cells.bv, p);
    }
    if (row.cells.spx0) {
      const spine: Vec3[] = [];
      for (let i = 0; row.cells[`spx${i}`]; i += 1) {
        spine.push([evalCell(row.cells[`spx${i}`], p), evalCell(row.cells[`spy${i}`], p), evalCell(row.cells[`spz${i}`], p)]);
      }
      spec.spine = spine;
      if (row.cells.rd !== undefined) spec.radii = evalCell(row.cells.rd, p);
      else if (row.cells.rd0 !== undefined) {
        const radii: number[] = [];
        for (let i = 0; row.cells[`rd${i}`] !== undefined; i += 1) radii.push(evalCell(row.cells[`rd${i}`], p));
        spec.radii = radii;
      } else if (row.cells.rd0a !== undefined) {
        const pairs: [number, number][] = [];
        for (let i = 0; row.cells[`rd${i}a`] !== undefined; i += 1) pairs.push([evalCell(row.cells[`rd${i}a`], p), evalCell(row.cells[`rd${i}b`], p)]);
        spec.radii = pairs as unknown as number[];
      }
    }
    if (row.struct) {
      const specAny = spec as unknown as Record<string, unknown>;
      for (const [field, template] of Object.entries(row.struct)) {
        specAny[field] = unflattenNumbers(`st.${field}`, template, row.cells, p);
      }
    }
    return spec;
  });

  // 反推必须是**无损**的：任何一行重建后与原行字节不等，就整族拒绝注册（而不是静默丢字段）。
  for (let si = 0; si < samples.length; si += 1) {
    const params: ParamValues = {};
    for (const name of usedDims) params[name] = dims[si][name as "span" | "height" | "width"];
    slotSigs.forEach((sig, i) => { params[i === 0 ? "palette" : `palette${i}`] = sig.split(",")[si]; });
    const rebuilt = build(params);
    const origin = samples[si].parts;
    if (rebuilt.length !== origin.length) return null;
    for (let ri = 0; ri < origin.length; ri += 1) {
      if (JSON.stringify(toRow(rebuilt[ri], decs[si][ri].mi as number)) !== JSON.stringify(origin[ri])) return null;
    }
  }

  const samplesParams: ParamValues[] = samples.map((_, si) => {
    const out: ParamValues = {};
    for (const name of usedDims) out[name] = dims[si][name as "span" | "height" | "width"];
    slotSigs.forEach((sig, i) => { out[i === 0 ? "palette" : `palette${i}`] = sig.split(",")[si]; });
    return out;
  });

  return {
    group,
    propGroup: { params, coverage, views, build },
    samples: samplesParams,
  };
}




/**
 * 内容道具：implicit（隐式装配 → 等值面网格）。
 *
 * 与其它 kind 的根本差别：它不「生成一张面」，而是**折叠一个距离场**再提等值面。
 * 于是「脸减去眼裂棱柱」「眼球藏在眼睑下只露一条弧」这类**可见性裁剪**第一次可写进配方；
 * 全部闭合壳并排的做法只能得到「鼓出来」或「被吞掉」。
 *
 * 参数（全部可 JSON 往返）：
 * ```json
 * { "resolution": 96,
 *   "buckets": [{ "label": 1, "material": "m_skin" }, { "label": 2, "material": "m_eye" }],
 *   "prims": [
 *     { "kind": "ellipsoid", "op": "union", "label": 1, "center": [0,0,0], "params": [0.052,0.046,0.03] },
 *     { "kind": "prism", "op": "subtract", "label": 0, "center": [0,0,0.03],
 *       "outline": [[-0.015,0.001],[0,0.013],[0.015,-0.001],[0,-0.012]] },
 *     { "kind": "sphere", "op": "union", "label": 2, "center": [0,0,0.006], "params": [0.02] } ] }
 * ```
 *
 * 两个刻意的设计：
 * - `outline` 让配方**不用手算轮廓点索引**：builder 负责把各 prim 的轮廓拼成一个点池并回填 start/count。
 *   手写索引是这一层最容易错、又最难看出错的地方（错一位就是轮廓整体旋转）。
 * - `bounds` 缺省时按各 prim 的解析包围盒自动求并集；包围盒填小了会把形状切掉，而且切得很难看，
 *   所以宁可由几何算，不让作者手填。
 */

import * as THREE from "three";
import type { PropBuilder } from "scene-framework-three";
import { SceneBakeError } from "../../errors.js";
import { buildImplicitMesh, type ImplicitBlendOp, type ImplicitPrim, type ImplicitPrimKind } from "../../bake/formula/shapeKernel.js";
import type { PropBuilderEntry, PropEmitGroup, PropParamSchema } from "./shared.js";

const PRIM_KINDS: readonly ImplicitPrimKind[] = ["sphere", "ellipsoid", "capsule", "roundedBox", "prism", "loft", "sectionLoft", "paint"];
const BLEND_OPS: readonly ImplicitBlendOp[] = ["union", "smoothUnion", "subtract", "smoothSubtract", "intersect"];

interface BucketSpec {
  readonly label: number;
  readonly material: string;
  /** 可选顶点色乘色（RGB，写入 COLOR_0，与 glTF 语义一致：乘到 baseColor）。 */
  readonly tint: BucketTint | null;
}

/**
 * 桶级顶点色规则（零三角、零贴图）：按对象空间到 `center` 的球半径在 inner→outer 间插值。
 * 用于虹膜这类无 UV 参数化、但需要径向渐变的隐式分区。
 */
interface BucketTint {
  readonly kind: "radial";
  readonly center: readonly [number, number, number];
  readonly radius: number;
  readonly inner: readonly [number, number, number];
  readonly outer: readonly [number, number, number];
  readonly power: number;
  /** 取距平面：xyz = 球半径；xy = 沿 Z 轴投影的圆柱半径（贴面分区用）。 */
  readonly plane: "xyz" | "xy";
}

interface PrimSpec {
  readonly kind: ImplicitPrimKind;
  readonly op: ImplicitBlendOp;
  readonly label: number;
  readonly center: readonly [number, number, number];
  readonly params: readonly number[];
  readonly k: number;
  readonly outline: readonly (readonly [number, number])[] | null;
  /** 放样体站表 `[y, cz, rx, rz]`，与 head 母线同一口径。 */
  readonly sections: readonly (readonly [number, number, number, number])[] | null;
  /** 任意截面放样站表：每站一个闭合环，环点相对环心的 `[dx, dz]`，逆时针、不重复首点。 */
  readonly rings: readonly (readonly [number, number, readonly (readonly [number, number])[]])[] | null;
}

interface ImplicitSpec {
  readonly resolution: number;
  readonly iso: number;
  readonly buckets: readonly BucketSpec[];
  readonly prims: readonly PrimSpec[];
  readonly bounds: readonly [number, number, number, number, number, number] | null;
}

function invalid(key: string, message: string, detail: Record<string, unknown> = {}): never {
  throw new SceneBakeError("props/param-invalid", `${key}: ${message}`, { key, ...detail });
}

function readNumber(
  source: Readonly<Record<string, unknown>>,
  key: string,
  fallback: number,
  min: number,
  max: number,
): number {
  const value = source[key];
  if (value === undefined) return fallback;
  if (typeof value !== "number" || !Number.isFinite(value) || value < min || value > max) {
    invalid(key, `必须是 ${min}..${max} 的数字，实际: ${String(value)}`, { value });
  }
  return value;
}

function readTriple(
  source: Readonly<Record<string, unknown>>,
  key: string,
  fallback: readonly [number, number, number],
): [number, number, number] {
  const value = source[key];
  if (value === undefined) return [fallback[0], fallback[1], fallback[2]];
  if (!Array.isArray(value) || value.length !== 3
    || value.some((item) => typeof item !== "number" || !Number.isFinite(item))) {
    invalid(key, "必须是三个数字", { value });
  }
  return [value[0] as number, value[1] as number, value[2] as number];
}

function readNumbers(value: unknown, key: string, maxLength: number): number[] {
  if (!Array.isArray(value)) invalid(key, "必须是数字数组", { value });
  if (value.length > maxLength) invalid(key, `最多 ${maxLength} 个数字，实际 ${value.length}`, { value });
  if (value.some((item) => typeof item !== "number" || !Number.isFinite(item))) {
    invalid(key, "必须是有限数字数组", { value });
  }
  return value as number[];
}

function parseSpec(params: Readonly<Record<string, unknown>>): ImplicitSpec {
  const rawBuckets = params["buckets"];
  if (!Array.isArray(rawBuckets) || rawBuckets.length === 0) {
    invalid("buckets", "至少要一个材质桶（label → material）");
  }

  const buckets: BucketSpec[] = [];
  for (const [index, raw] of rawBuckets.entries()) {
    if (!raw || typeof raw !== "object") invalid(`buckets[${index}]`, "必须是对象");
    const bucket = raw as Record<string, unknown>;
    const material = bucket["material"];
    if (typeof material !== "string" || material.length === 0) {
      invalid(`buckets[${index}].material`, "缺材质 id");
    }
    const label = Math.round(readNumber(bucket, "label", 0, 0, 1e6));
    if (buckets.some((item) => item.label === label)) {
      invalid(`buckets[${index}].label`, `label 重复: ${label}`);
    }
    let tint: BucketTint | null = null;
    if (bucket["tint"] !== undefined && bucket["tint"] !== null) {
      const rawTint = bucket["tint"];
      if (typeof rawTint !== "object") invalid(`buckets[${index}].tint`, "必须是对象");
      const source = rawTint as Record<string, unknown>;
      const kind = source["kind"] ?? "radial";
      if (kind !== "radial") invalid(`buckets[${index}].tint.kind`, `只支持 radial，实际: ${String(kind)}`);
      const center = readTriple(source, "center", [0, 0, 0]);
      const radius = readNumber(source, "radius", 0.01, 1e-6, 1e3);
      const inner = readTriple(source, "inner", [1, 1, 1]);
      const outer = readTriple(source, "outer", [0.5, 0.5, 0.5]);
      const power = readNumber(source, "power", 1, 0.05, 16);
      const planeRaw = source["plane"] ?? "xyz";
      if (planeRaw !== "xyz" && planeRaw !== "xy") invalid(`buckets[${index}].tint.plane`, `只支持 xyz / xy，实际: ${String(planeRaw)}`);
      tint = { kind: "radial", center, radius, inner, outer, power, plane: planeRaw };
    }
    buckets.push({ label, material, tint });
  }

  const rawPrims = params["prims"];
  if (!Array.isArray(rawPrims) || rawPrims.length === 0) invalid("prims", "至少要一个基本体");
  if (rawPrims.length > 512) invalid("prims", `最多 512 个基本体，实际 ${rawPrims.length}`);

  const prims: PrimSpec[] = [];
  for (const [index, raw] of rawPrims.entries()) {
    if (!raw || typeof raw !== "object") invalid(`prims[${index}]`, "必须是对象");
    const prim = raw as Record<string, unknown>;
    const kind = prim["kind"];
    if (typeof kind !== "string" || !PRIM_KINDS.includes(kind as ImplicitPrimKind)) {
      invalid(`prims[${index}].kind`, `只支持 ${PRIM_KINDS.join(" / ")}，实际: ${String(kind)}`);
    }
    const op = prim["op"] ?? "union";
    if (typeof op !== "string" || !BLEND_OPS.includes(op as ImplicitBlendOp)) {
      invalid(`prims[${index}].op`, `只支持 ${BLEND_OPS.join(" / ")}，实际: ${String(op)}`);
    }
    const label = Math.round(readNumber(prim, "label", 0, 0, 1e6));
    const shapeParams = prim["params"] === undefined ? [] : readNumbers(prim["params"], `prims[${index}].params`, 6);

    let outline: (readonly [number, number])[] | null = null;
    if (prim["outline"] !== undefined) {
      if (kind !== "prism" && kind !== "paint") invalid(`prims[${index}].outline`, "只有 prism / paint 能用 outline");
      const rawOutline = prim["outline"];
      if (!Array.isArray(rawOutline) || rawOutline.length < 3) {
        invalid(`prims[${index}].outline`, "至少要三个点");
      }
      outline = rawOutline.map((point, pointIndex) => {
        if (!Array.isArray(point) || point.length !== 2
          || point.some((item) => typeof item !== "number" || !Number.isFinite(item))) {
          invalid(`prims[${index}].outline[${pointIndex}]`, "必须是 [x,y]");
        }
        return [point[0] as number, point[1] as number] as const;
      });
    }

    let sections: (readonly [number, number, number, number])[] | null = null;
    if (prim["sections"] !== undefined) {
      if (kind !== "loft") invalid(`prims[${index}].sections`, "只有 loft 能用 sections");
      const rawSections = prim["sections"];
      if (!Array.isArray(rawSections) || rawSections.length < 2) {
        invalid(`prims[${index}].sections`, "至少两个截面站");
      }
      sections = rawSections.map((row, rowIndex) => {
        if (!Array.isArray(row) || row.length !== 4
          || row.some((item: unknown) => typeof item !== "number" || !Number.isFinite(item))) {
          invalid(`prims[${index}].sections[${rowIndex}]`, "必须是 [y, cz, rx, rz]");
        }
        if (row[2] <= 0 || row[3] <= 0) {
          invalid(`prims[${index}].sections[${rowIndex}]`, "半径必须为正");
        }
        return [row[0], row[1], row[2], row[3]] as const;
      });
      for (let row = 1; row < sections.length; row++) {
        if (sections[row]![0] <= sections[row - 1]![0]) {
          invalid(`prims[${index}].sections`, "站必须按 y 严格递增");
        }
      }
    }

    let rings: (readonly [number, number, readonly (readonly [number, number])[]])[] | null = null;
    if (prim["rings"] !== undefined) {
      if (kind !== "sectionLoft") invalid(`prims[${index}].rings`, "只有 sectionLoft 能用 rings");
      const rawRings = prim["rings"];
      if (!Array.isArray(rawRings) || rawRings.length < 2) {
        invalid(`prims[${index}].rings`, "至少两个环站");
      }
      let ringCount = 0;
      rings = rawRings.map((row, rowIndex) => {
        if (!Array.isArray(row) || row.length !== 3) {
          invalid(`prims[${index}].rings[${rowIndex}]`, "必须是 [y, cz, [[dx,dz],…]]");
        }
        const y = row[0];
        const cz = row[1];
        const points = row[2];
        if (typeof y !== "number" || !Number.isFinite(y) || typeof cz !== "number" || !Number.isFinite(cz)) {
          invalid(`prims[${index}].rings[${rowIndex}]`, "y 与 cz 必须是有限数字");
        }
        if (!Array.isArray(points) || points.length < 3) {
          invalid(`prims[${index}].rings[${rowIndex}].points`, "环至少 3 个点");
        }
        if (ringCount === 0) ringCount = points.length;
        if (points.length !== ringCount) {
          invalid(`prims[${index}].rings[${rowIndex}].points`, `每站环点数必须一致（首站 ${ringCount}，本站 ${points.length}）`);
        }
        const ring = points.map((point, pointIndex) => {
          if (!Array.isArray(point) || point.length !== 2
            || point.some((item) => typeof item !== "number" || !Number.isFinite(item))) {
            invalid(`prims[${index}].rings[${rowIndex}].points[${pointIndex}]`, "必须是 [dx,dz]");
          }
          return [point[0] as number, point[1] as number] as const;
        });
        return [y, cz, ring] as const;
      });
      for (let row = 1; row < rings.length; row++) {
        if (rings[row]![0] <= rings[row - 1]![0]) {
          invalid(`prims[${index}].rings`, "站必须按 y 严格递增");
        }
      }
    }

    prims.push({
      kind: kind as ImplicitPrimKind,
      op: op as ImplicitBlendOp,
      label,
      center: readTriple(prim, "center", [0, 0, 0]),
      params: shapeParams,
      k: readNumber(prim, "k", 0, 0, 1),
      outline,
      sections,
      rings,
    });
  }

  const rawBounds = params["bounds"];
  let bounds: readonly [number, number, number, number, number, number] | null = null;
  if (rawBounds !== undefined) {
    if (!Array.isArray(rawBounds) || rawBounds.length !== 6) {
      invalid("bounds", "必须是 [minX,minY,minZ,maxX,maxY,maxZ]");
    }
    const values = readNumbers(rawBounds, "bounds", 6);
    if (values[3]! <= values[0]! || values[4]! <= values[1]! || values[5]! <= values[2]!) {
      invalid("bounds", "max 必须逐轴大于 min");
    }
    bounds = [values[0]!, values[1]!, values[2]!, values[3]!, values[4]!, values[5]!];
  }

  return {
    resolution: Math.round(readNumber(params, "resolution", 64, 4, 256)),
    iso: readNumber(params, "iso", 0, -1, 1),
    buckets,
    prims,
    bounds,
  };
}

/** 单个 prim 的解析包围盒（用于自动求 bounds）。 */
function primBounds(prim: PrimSpec): [number, number, number, number, number, number] {
  const [cx, cy, cz] = prim.center;
  const p = prim.params;
  switch (prim.kind) {
    case "sphere": {
      const r = p[0] ?? 0.05;
      return [cx - r, cy - r, cz - r, cx + r, cy + r, cz + r];
    }
    case "ellipsoid":
    case "paint":
      return [cx - (p[0] ?? 0.05), cy - (p[1] ?? 0.05), cz - (p[2] ?? 0.05), cx + (p[0] ?? 0.05), cy + (p[1] ?? 0.05), cz + (p[2] ?? 0.05)];
    case "capsule": {
      const r = p[3] ?? 0.02;
      const ex = p[0] ?? 0, ey = p[1] ?? 0, ez = p[2] ?? 0;
      return [
        cx - Math.abs(ex) - r, cy - Math.abs(ey) - r, cz - Math.abs(ez) - r,
        cx + Math.abs(ex) + r, cy + Math.abs(ey) + r, cz + Math.abs(ez) + r,
      ];
    }
    case "roundedBox": {
      const r = p[3] ?? 0;
      return [
        cx - (p[0] ?? 0.05) - r, cy - (p[1] ?? 0.05) - r, cz - (p[2] ?? 0.05) - r,
        cx + (p[0] ?? 0.05) + r, cy + (p[1] ?? 0.05) + r, cz + (p[2] ?? 0.05) + r,
      ];
    }
    case "prism": {
      let extent = 0;
      for (const point of prim.outline ?? []) extent = Math.max(extent, Math.abs(point[0]), Math.abs(point[1]));
      const halfDepth = p[2] ?? 0.05;
      return [cx - extent, cy - extent, cz - halfDepth, cx + extent, cy + extent, cz + halfDepth];
    }
    case "loft": {
      const rows = prim.sections ?? [];
      if (rows.length === 0) return [cx, cy, cz, cx, cy, cz];
      let minY = Number.POSITIVE_INFINITY, maxY = Number.NEGATIVE_INFINITY;
      let minX = Number.POSITIVE_INFINITY, maxX = Number.NEGATIVE_INFINITY;
      let minZ = Number.POSITIVE_INFINITY, maxZ = Number.NEGATIVE_INFINITY;
      for (const [y, sectionCz, rx, rz] of rows) {
        minY = Math.min(minY, y);
        maxY = Math.max(maxY, y);
        minX = Math.min(minX, -rx);
        maxX = Math.max(maxX, rx);
        minZ = Math.min(minZ, sectionCz - rz);
        maxZ = Math.max(maxZ, sectionCz + rz);
      }
      return [cx + minX, cy + minY, cz + minZ, cx + maxX, cy + maxY, cz + maxZ];
    }
    case "sectionLoft": {
      const rows = prim.rings ?? [];
      if (rows.length === 0) return [cx, cy, cz, cx, cy, cz];
      let minY = Number.POSITIVE_INFINITY, maxY = Number.NEGATIVE_INFINITY;
      let minX = Number.POSITIVE_INFINITY, maxX = Number.NEGATIVE_INFINITY;
      let minZ = Number.POSITIVE_INFINITY, maxZ = Number.NEGATIVE_INFINITY;
      for (const [y, ringCz, points] of rows) {
        minY = Math.min(minY, y);
        maxY = Math.max(maxY, y);
        for (const [dx, dz] of points) {
          minX = Math.min(minX, dx);
          maxX = Math.max(maxX, dx);
          minZ = Math.min(minZ, ringCz + dz);
          maxZ = Math.max(maxZ, ringCz + dz);
        }
      }
      const grow = p[3] ?? 0;
      return [cx + minX - grow, cy + minY, cz + minZ - grow, cx + maxX + grow, cy + maxY, cz + maxZ + grow];
    }
    default:
      invalid("prims.kind", `未实现的包围盒: ${prim.kind}`);
  }
}

function unionBounds(
  prims: readonly PrimSpec[],
): [number, number, number, number, number, number] {
  const out: [number, number, number, number, number, number] = [
    Number.POSITIVE_INFINITY, Number.POSITIVE_INFINITY, Number.POSITIVE_INFINITY,
    Number.NEGATIVE_INFINITY, Number.NEGATIVE_INFINITY, Number.NEGATIVE_INFINITY,
  ];
  for (const prim of prims) {
    const box = primBounds(prim);
    for (let axis = 0; axis < 3; axis++) {
      out[axis] = Math.min(out[axis], box[axis]);
      out[axis + 3] = Math.max(out[axis + 3], box[axis + 3]);
    }
  }
  // 留一格余量：等值面在包围盒边上被切断会留下开口边，看起来像「模型破了个洞」。
  const pad = 0.04;
  for (let axis = 0; axis < 3; axis++) {
    const size = out[axis + 3] - out[axis];
    out[axis] -= size * pad;
    out[axis + 3] += size * pad;
  }
  return out;
}

/**
 * 逐三角平面投影 UV。
 *
 * 为什么不用 `ensurePlanarUv`：它是**逐顶点**按法线最大分量挑投影面，相邻顶点被投到不同平面，
 * 于是三角形在 UV 空间被压成零面积（实测 30 266/228 884 个三角 UV 面积为零，门禁判 error），
 * 皮肤纹理也跟着拉成一张网格。
 *
 * 为什么也不能整块共用一个轴：隐式体是闭合的（补片有外表面、洞壁、埋在头里的侧壁），
 * 任何单一投影方向都会把垂直于它的那一族面压成线。所以按**三角形**选轴：
 * 面法线的主分量决定投到哪个坐标平面，一个三角形三个角用同一个平面 —— UV 在角上不连续，
 * 但每个三角形都有非零 UV 面积，这是无参数化网格唯一稳的做法。
 *
 * 这里顶点已经是按三角形拆开的（分桶时每个三角独立取顶点），所以逐三角写 UV 不会互相覆盖。
 */
/**
 * UV 统一用**毫米**（×1000），不用米。
 * 原因是几何门禁按「UV 面积 < 1e-9」判退化，这个阈值是绝对量：
 * 米制下 0.3 mm 的三角 UV 面积只有 5e-8 量级，Float32 在 0.03 这种坐标上
 * 的量化步长就有 1.8e-9，面积直接掉到 0；毫米制把面积放大 1e6，同样的三角
 * 稳定在 5e-2，判定不再受尺度影响。
 * 隐式件的材质都是程序化纯色（无 UV 采样），换单位没有副作用。
 */
const UV_UNIT = 1000;
function perTrianglePlanarUv(
  positions: readonly number[],
  indices: readonly number[],
): Float32Array {
  const count = positions.length / 3;
  const out = new Float32Array(count * 2);
  for (let t = 0; t + 2 < indices.length; t += 3) {
    const a = indices[t]!;
    const b = indices[t + 1]!;
    const c = indices[t + 2]!;
    const ax = positions[a * 3]!, ay = positions[a * 3 + 1]!, az = positions[a * 3 + 2]!;
    const ux = positions[b * 3]! - ax, uy = positions[b * 3 + 1]! - ay, uz = positions[b * 3 + 2]! - az;
    const vx = positions[c * 3]! - ax, vy = positions[c * 3 + 1]! - ay, vz = positions[c * 3 + 2]! - az;
    const nx = Math.abs((uy * vz) - (uz * vy));
    const ny = Math.abs((uz * vx) - (ux * vz));
    const nz = Math.abs((ux * vy) - (uy * vx));
    let pick: 0 | 1 | 2 = 2;
    if (ny >= nx && ny >= nz) pick = 1;
    else if (nx >= nz) pick = 0;
    for (const v of [a, b, c]) {
      const x = positions[v * 3]! * UV_UNIT;
      const y = positions[v * 3 + 1]! * UV_UNIT;
      const z = positions[v * 3 + 2]! * UV_UNIT;
      if (pick === 1) {
        out[v * 2] = x;
        out[v * 2 + 1] = z;
      } else if (pick === 0) {
        out[v * 2] = z;
        out[v * 2 + 1] = y;
      } else {
        out[v * 2] = x;
        out[v * 2 + 1] = y;
      }
    }
  }
  return out;
}

export function createImplicitProp(emitGroup: PropEmitGroup): PropBuilderEntry {
  const schema: PropParamSchema = {
    kind: "implicit",
    params: [
      { name: "resolution", type: "number", default: "64", note: "每轴格数 4–256；顶点≈表面积/格距²" },
      { name: "prims", type: "object[]", default: "必填", note: "基本体：{kind, op, label, center, params, outline, k}" },
      { name: "buckets", type: "object[]", default: "必填", note: "分区材质：{label, material, tint?}；tint 为 {kind:\"radial\", center, radius, inner, outer, power?, plane?} 顶点色径向乘色（plane=xy 沿 Z 投影）" },
      { name: "bounds", type: "[6]", default: "自动", note: "包围盒；缺省按各 prim 解析包围盒求并" },
      { name: "iso", type: "number", default: "0", note: "等值面值" },
    ],
  };

  const builder: PropBuilder = {
    kind: schema.kind,
    build(ctx, params, object) {
      const spec = parseSpec(params);

      // 轮廓点池：配方写 outline，索引由这里回填——手写索引错一位就会让轮廓整体错位。
      const contour: [number, number][] = [];
      const prims: ImplicitPrim[] = spec.prims.map((prim, index) => {
        let shape = prim.params;
        if (prim.outline) {
          const start = contour.length;
          for (const point of prim.outline) contour.push([point[0], point[1]]);
          // prism 的 params 口径：[起始索引, 点数, 半深度]
          shape = [start, prim.outline.length, shape[2] ?? 0.05];
          // paint 复用轮廓池，靠 P5 子类型 = 1 声明「我这次是挤出形状而不是椭球」。
          // 不能让 kind 自己区分：kind 只有一个值，而 paint 要能给任意形状分区。
          if (prim.kind === "paint") shape = [shape[0]!, shape[1]!, shape[2]!, 0, 0, 1];
        }
        if (prim.sections) {
          const start = contour.length;
          for (const [y, sectionCz, rx, rz] of prim.sections) {
            contour.push([y, sectionCz]);
            contour.push([rx, rz]);
          }
          // loft 的 params 口径：[站表起始索引, 点数(=2×站数), 0, 法向外扩]
          shape = [start, prim.sections.length * 2, 0, shape[3] ?? 0];
        }
        if (prim.rings) {
          const start = contour.length;
          const ringCount = prim.rings[0]![2].length;
          for (const [y, ringCz, points] of prim.rings) {
            contour.push([y, ringCz]);
            for (const [dx, dz] of points) contour.push([dx, dz]);
          }
          // sectionLoft 的 params 口径：[站表起始索引, 站数, 每站环点数, 法向外扩]
          shape = [start, prim.rings.length, ringCount, shape[3] ?? 0];
        }
        if (prim.kind === "prism" && !prim.outline) {
          invalid(`prims[${index}]`, "prism 必须给 outline（或用 params 手写索引，不推荐）");
        }
        if (prim.kind === "loft" && !prim.sections) {
          invalid(`prims[${index}]`, "loft 必须给 sections（或用 params 手写索引，不推荐）");
        }
        if (prim.kind === "sectionLoft" && !prim.rings) {
          invalid(`prims[${index}]`, "sectionLoft 必须给 rings（或用 params 手写索引，不推荐）");
        }
        return {
          kind: prim.kind,
          op: prim.op,
          label: prim.label,
          center: prim.center,
          params: shape,
          k: prim.k,
        };
      });

      const box = spec.bounds ?? unionBounds(spec.prims);

      // 惰性 + 记忆：同一份参数在一批里被多次引用时只跑一次内核。
      let built: Map<string, THREE.BufferGeometry> | null = null;
      const geometries = (): ReadonlyMap<string, THREE.BufferGeometry> => {
        if (built) return built;

        const mesh = buildImplicitMesh({
          resolution: spec.resolution,
          prims,
          contour,
          iso: spec.iso,
          min: [box[0], box[1], box[2]],
          max: [box[3], box[4], box[5]],
        });

        // 按顶点标签分桶，逐桶剪一份顶点（索引重映射）。
        // 不共享 attribute 是因为每个 bucket 是独立 draw；共享会让 GPU 侧重复上传同一份缓冲。
        const byLabel = new Map<number, { positions: number[]; normals: number[]; indices: number[] }>();
        for (let t = 0; t < mesh.triangleCount; t++) {
          const a = mesh.indices[t * 3]!;
          const label = mesh.labels[a]!;
          let sink = byLabel.get(label);
          if (!sink) {
            sink = { positions: [], normals: [], indices: [] };
            byLabel.set(label, sink);
          }
          const remap = new Map<number, number>();
          for (let corner = 0; corner < 3; corner++) {
            const v = mesh.indices[t * 3 + corner]!;
            let local = remap.get(v);
            if (local === undefined) {
              local = sink.positions.length / 3;
              remap.set(v, local);
              sink.positions.push(mesh.positions[v * 3]!, mesh.positions[v * 3 + 1]!, mesh.positions[v * 3 + 2]!);
              sink.normals.push(mesh.normals[v * 3]!, mesh.normals[v * 3 + 1]!, mesh.normals[v * 3 + 2]!);
            }
            sink.indices.push(local);
          }
        }

        built = new Map<string, THREE.BufferGeometry>();
        for (const [label, sink] of byLabel) {
          const geometry = new THREE.BufferGeometry();
          geometry.setAttribute("position", new THREE.Float32BufferAttribute(sink.positions, 3));
          geometry.setAttribute("normal", new THREE.Float32BufferAttribute(sink.normals, 3));
          geometry.setIndex(sink.indices);
          const uv = perTrianglePlanarUv(sink.positions, sink.indices);
          geometry.setAttribute("uv", new THREE.BufferAttribute(uv, 2));
          const tint = spec.buckets.find((bucket) => bucket.label === label)?.tint ?? null;
          if (tint) {
            const colors = new Float32Array((sink.positions.length / 3) * 3);
            const [cx, cy, cz] = tint.center;
            for (let v = 0; v < colors.length / 3; v++) {
              const dx = sink.positions[v * 3]! - cx;
              const dy = sink.positions[v * 3 + 1]! - cy;
              const dz = tint.plane === "xy" ? 0 : sink.positions[v * 3 + 2]! - cz;
              const t = Math.min(1, Math.hypot(dx, dy, dz) / tint.radius) ** tint.power;
              for (let c = 0; c < 3; c++) {
                colors[v * 3 + c] = tint.inner[c]! * (1 - t) + tint.outer[c]! * t;
              }
            }
            geometry.setAttribute("color", new THREE.BufferAttribute(colors, 3));
          }
          if (process.env["SCENEBAKE_UV_DEBUG"]) {
            let bad = 0;
            const idx = sink.indices;
            for (let t = 0; t + 2 < idx.length; t += 3) {
              const a = idx[t]!, b = idx[t + 1]!, c = idx[t + 2]!;
              const ar = Math.abs(
                (uv[b * 2]! - uv[a * 2]!) * (uv[c * 2 + 1]! - uv[a * 2 + 1]!)
                - (uv[c * 2]! - uv[a * 2]!) * (uv[b * 2 + 1]! - uv[a * 2 + 1]!),
              ) * 0.5;
              if (!(ar > 1e-9)) bad++;
            }
            process.stderr.write(`[uv-dbg] bucket=${label} tris=${idx.length / 3} bad=${bad} verts=${sink.positions.length / 3}\n`);
          }
          geometry.computeBoundingBox();
          geometry.computeBoundingSphere();
          built.set(String(label), geometry);
        }
        return built;
      };

      // 只登记真的有三角形的桶。
      const available = new Set(geometries().keys());
      const active = spec.buckets.filter((bucket) => available.has(String(bucket.label)));
      if (active.length === 0) {
        throw new SceneBakeError(
          "props/param-invalid",
          `隐式场没有产出任何三角形：检查 resolution（${spec.resolution}）与包围盒是否覆盖了 prims`,
          { resolution: spec.resolution, box },
        );
      }
      for (const bucket of spec.buckets) {
        if (!available.has(String(bucket.label))) {
          // 落空的桶不是错误（subtract 会吃掉整块），但要说出来，否则「某个件不见了」很难查。
          process.stderr.write(`[props/implicit] 桶 label=${bucket.label} 没有三角形，已跳过\n`);
        }
      }

      emitGroup(ctx, "implicit", params, object, {
        buckets: active.map((bucket) => ({ id: String(bucket.label), material: bucket.material })),
        geometries,
      });
    },
  };

  return { schema, builder };
}


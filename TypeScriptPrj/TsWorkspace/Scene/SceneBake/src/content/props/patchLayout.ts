/**
 * 内容道具：patchLayout（面片布局）。
 *
 * 与 quadTopology 的分工：
 * - `quadTopology` 造**带孔的环带**（眼周：外缘 → 眼裂），孔是真孔；
 * - `patchLayout` 造**任意四边区域**（额头、颊、鼻梁、口周），边界是自由曲线。
 *
 * 两者共用「命名曲线」这一层语义，所以可以拼在同一张脸上：
 * 眼周环带的外缘曲线，同时也是相邻 Coons 片的边界曲线，共索引、零缝。
 *
 * 参数是拓扑声明的直译：
 * - `curves`：命名曲线表，每条是自由点列（生成端按弧长等分）；
 * - `patches`：四边引用表，`{id, c0, c1, d0, d1, depth, normal}`。
 */

import type { PropBuilder } from "scene-framework-three";
import { applyShapePost } from "../../bake/post/post.js";
import { buildPatchLayout, type PatchLayoutSpec, type PathBandSpec } from "../../bake/shape/patchLayout.js";
import type { BoundaryCurve, CoonsPatchSpec, EdgeRef, Point3 } from "../../bake/shape/coons.js";
import { readNumber, readWarp } from "../../bake/params/readers/index.js";
import type { PropBuilderEntry, PropEmit } from "./shared.js";

interface RawCurve {
  readonly id?: unknown;
  readonly points?: unknown;
}

interface RawPatch {
  readonly id?: unknown;
  readonly c0?: unknown;
  readonly c1?: unknown;
  readonly d0?: unknown;
  readonly d1?: unknown;
  /** `[起点, 峰值]`，u 方向余弦 × v 方向余弦的钟形，峰值在 (0.5, 0.5)。 */
  readonly depth?: unknown;
  readonly normal?: unknown;
}

function readPoint(value: unknown, label: string): Point3 {
  if (!Array.isArray(value) || value.length < 3) throw new Error(`patchLayout: ${label} 必须是 [x,y,z]`);
  const [a, b, c] = value as unknown[];
  if (typeof a !== "number" || typeof b !== "number" || typeof c !== "number") {
    throw new Error(`patchLayout: ${label} 的三个分量必须是数字`);
  }
  return [a, b, c];
}

function readCurve(raw: RawCurve, index: number): BoundaryCurve {
  const id = typeof raw.id === "string" && raw.id.length > 0 ? raw.id : `curve${index}`;
  if (!Array.isArray(raw.points)) throw new Error(`patchLayout: 曲线 "${id}" 缺 points`);
  const points = (raw.points as unknown[]).map((p, i) => readPoint(p, `曲线 "${id}" 第 ${i} 点`));
  if (points.length < 2) throw new Error(`patchLayout: 曲线 "${id}" 至少 2 个点`);
  return { id, points, closed: (raw as { closed?: unknown }).closed === true };
}

interface RawBand {
  readonly id?: unknown;
  readonly outer?: unknown;
  readonly inner?: unknown;
  readonly rings?: unknown;
  readonly depth?: unknown;
  readonly normal?: unknown;
}

function readBand(raw: RawBand, index: number): PathBandSpec {
  if (typeof raw.outer !== "string" || typeof raw.inner !== "string") {
    throw new Error(`patchLayout: bands[${index}] 缺 outer / inner 曲线名`);
  }
  const rings = typeof raw.rings === "number" ? raw.rings : 3;
  let depth: ((u: number) => number) | undefined;
  if (Array.isArray(raw.depth) && raw.depth.length === 2) {
    const pair = raw.depth as unknown[];
    const start = typeof pair[0] === "number" ? pair[0] : 0;
    const peak = typeof pair[1] === "number" ? pair[1] : 0;
    // 与 shellHoles 同一口径：u=0 外环、u=1 内环，半正弦单调升、末端导数为 0。
    depth = (u: number) => start + (peak - start) * Math.sin((Math.PI * u) / 2);
  }
  let normal: Point3 | undefined;
  if (Array.isArray(raw.normal) && raw.normal.length === 3) {
    normal = readPoint(raw.normal, `bands[${index}].normal`);
  }
  return {
    id: typeof raw.id === "string" && raw.id.length > 0 ? raw.id : `band${index}`,
    outer: raw.outer,
    inner: raw.inner,
    rings,
    depth,
    normal,
  };
}

function readEdge(value: unknown, label: string): EdgeRef {
  if (typeof value === "string" && value.length > 0) return { curve: value };
  if (typeof value === "object" && value !== null) {
    const row = value as Record<string, unknown>;
    const curve = row["curve"];
    if (typeof curve !== "string" || curve.length === 0) {
      throw new Error(`patchLayout: ${label} 缺 curve 名`);
    }
    let range: [number, number] | undefined;
    const rawRange = row["range"];
    if (rawRange !== undefined) {
      if (!Array.isArray(rawRange) || rawRange.length !== 2) {
        throw new Error(`patchLayout: ${label} 的 range 必须是 [起, 止]`);
      }
      const a = rawRange[0];
      const b = rawRange[1];
      if (!Number.isInteger(a) || !Number.isInteger(b)) {
        throw new Error(`patchLayout: ${label} 的 range 必须是整数索引`);
      }
      range = [a as number, b as number];
    }
    return { curve, reversed: row["reversed"] === true, range };
  }
  throw new Error(`patchLayout: ${label} 必须是曲线名或 {curve,reversed,range}`);
}

function readPatch(raw: RawPatch, index: number): CoonsPatchSpec {
  const id = typeof raw.id === "string" && raw.id.length > 0 ? raw.id : `patch${index}`;
  let depth: ((u: number, v: number) => number) | undefined;
  if (Array.isArray(raw.depth)) {
    const pair = raw.depth as unknown[];
    const start = typeof pair[0] === "number" ? pair[0] : 0;
    const peak = typeof pair[1] === "number" ? pair[1] : 0;
    // 双余弦钟形：四边为 0、中心为峰。用 (1−cosπu)(1−cosπv)/4 而不是正弦乘积，
    // 因为正弦乘积的峰值面是一个「十字脊」，会在片中央留下一条亮线。
    depth = (u: number, v: number) =>
      start + (peak - start) * (((1 - Math.cos(Math.PI * u)) * (1 - Math.cos(Math.PI * v))) / 4);
  }
  let normal: Point3 | undefined;
  if (Array.isArray(raw.normal) && raw.normal.length === 3) {
    normal = readPoint(raw.normal, `patches[${index}].normal`);
  }
  return {
    id,
    c0: readEdge(raw.c0, `patches[${index}].c0`),
    c1: readEdge(raw.c1, `patches[${index}].c1`),
    d0: readEdge(raw.d0, `patches[${index}].d0`),
    d1: readEdge(raw.d1, `patches[${index}].d1`),
    depth,
    normal,
  };
}

export function createPatchLayoutProp(emit: PropEmit): PropBuilderEntry {
  const schema = {
    kind: "patchLayout",
    params: [
      {
        name: "curves",
        type: "array<{id,points}>",
        default: "[]",
        note: "命名边界曲线。点按弧长等分给出；相邻片引用同一条曲线即共边零缝",
      },
      {
        name: "patches",
        type: "array<{id,c0,c1,d0,d1,depth,normal}>",
        default: "[]",
        note: "Coons 四边片。c0/c1 沿 u，d0/d1 沿 v；点数必须成对相等（边即拓扑）",
      },
      {
        name: "bands",
        type: "array<{id,outer,inner,rings,depth,normal}>",
        default: "[]",
        note: "环带片：两条等长闭环之间铺同心环，内环即孔。外环曲线可同时被相邻片引用 → 零缝",
      },
      { name: "thickness", type: "number", default: "0", note: "壳厚（米）0–0.2；0 = 单层" },
      { name: "warp", type: "{axis,f,tip}", default: "关", note: "通用变形（定型后施加）" },
      { name: "material", type: "string", default: "m_default", note: "材质 id" },
    ],
  } as const;

  const builder: PropBuilder = {
    kind: schema.kind,
    build(ctx, params, object) {
      const rawCurves = Array.isArray(params["curves"]) ? (params["curves"] as RawCurve[]) : [];
      const rawPatches = Array.isArray(params["patches"]) ? (params["patches"] as RawPatch[]) : [];
      const rawBands = Array.isArray(params["bands"]) ? (params["bands"] as RawBand[]) : [];
      if (rawCurves.length === 0) throw new Error("patchLayout: curves 不能为空");
      if (rawPatches.length === 0 && rawBands.length === 0) {
        throw new Error("patchLayout: patches 与 bands 不能同时为空");
      }

      const layout: PatchLayoutSpec = {
        curves: rawCurves.map(readCurve),
        patches: rawPatches.map(readPatch),
        bands: rawBands.map(readBand),
      };
      const thickness = readNumber(params, "thickness", 0, 0, 0.2);

      emit(ctx, "patchLayout", params, object, () => {
        const built = buildPatchLayout(layout);
        const posted = applyShapePost(built.geometry, {
          warp: readWarp(params),
          thickness,
        });
        // 曲线索引必须挂在**最终**几何上：applyShapePost 会新建 geometry，userData 不继承。
        posted.userData["patchLayout"] = {
          curves: Object.fromEntries([...built.curves].map(([key, value]) => [key, [...value]])),
          stats: built.stats,
        };
        return posted;
      });
    },
  };

  return { schema, builder };
}

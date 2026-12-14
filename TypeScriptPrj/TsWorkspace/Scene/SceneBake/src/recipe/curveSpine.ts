/**
 * 空间曲线脊线（curve spine）：让 `sweep` / 曲面件的脊线写成「控制点 + 曲线类型 + 采样数」，
 * 而不是一站一坐标地手抄。
 *
 * 与剖面公式层的分工：那层管**半径/厚度剖面**（1D、沿轴、单调），这层管**走向**
 * （2D/3D、沿弧长）。两层都只做参数归一化，展开后与手写点列逐字段同构——几何工厂、缓存键、
 * 预算、门禁完全无感。
 *
 * 关键点是**执行时机**：本层必须排在 `resolveDerive` **之后**。因为控制点最常见的写法就是
 * 引用骨架：
 *
 * ```jsonc
 * "spine": { "kind": "catmull", "arcLength": true, "samples": 9,
 *            "points": [["@bone.hip.0", "@bone.hip.1", 0.012],
 *                       ["@bone.waist.0", "@bone.waist.1", 0.016],
 *                       ["@bone.chest.0", "@bone.chest.1", 0.02]] }
 * ```
 *
 * 派生层先把 `@bone.*` 解成数字，本层才采得动。这一条把「骨架半成品」（`recipe/skeleton.ts`
 * 的 26 个骨点）真正用起来：改身高/站姿/头身比，曲线跟着动，曲线驱动的曲面也一起动。
 *
 * 曲线库（`decl.curves`）：同一条曲线常被多个件共用（下颌线同时定义头壳下沿与脸颊前缘）。
 * 库里写一次，节点里用 `{ "curve": "jawLine", "samples": 11 }` 引用，局部只覆盖采样数。
 *
 * 只增不改：`spine` 是数组时原样透传，不碰历史配方。
 */

import type { SceneDecl } from "scene-framework";
import { SceneBakeError } from "../errors.js";
import { readCurveSpec, sampleCurve, type CurveSpec } from "../bake/formula/curve.js";
import { analyzeJoints, checkContinuity } from "../bake/formula/segments.js";

export interface CurveSpineReport {
  /** 被展开成点列的节点数。 */
  readonly spines: number;
  /** 曲线库条目数（`decl.curves` 的键数；没有就是 0）。 */
  readonly library: number;
  /** 逐节点的「谁用了哪条曲线、采了几站」，进报告用。 */
  readonly entries: readonly {
    readonly id: string;
    readonly curve: string;
    readonly kind: string;
    readonly samples: number;
    readonly arcLength: boolean;
    /** 段结构曲线的接头数（只有 `kind: "segments"` 才有）。 */
    readonly joints?: number;
    /** 接头最大切向夹角（度）：不写 `continuity` 时也记录，方便事后查「这道折是哪来的」。 */
    readonly maxJointAngleDeg?: number;
    /** 声明的连续性（`G1` / `G2`），没声明就是 undefined。 */
    readonly continuity?: string;
  }[];
}

export interface CurveSpineResult {
  readonly decl: SceneDecl;
  readonly report: CurveSpineReport;
}

type Params = Record<string, unknown>;

function paramsOf(node: unknown): Params | null {
  const params = (node as { params?: unknown }).params;
  return params && typeof params === "object" && !Array.isArray(params) ? (params as Params) : null;
}

/**
 * 合并「库里的曲线」与「节点里的覆盖」。
 *
 * 覆盖只允许 sampling 相关字段（`samples` / `kind` / `arcLength`）：控制点是曲线身份的一部分，
 * 允许局部改写会让「同一条曲线」在不同件里变成两条，这层就没意义了。所以局部写 `points`
 * 直接报错，逼调用方要么改库里那条，要么在节点里写成独立的点列（数组形态）。
 */
function mergeSpec(librarySpec: CurveSpec, override: Params, key: string): CurveSpec {
  if (override["points"] !== undefined) {
    throw new SceneBakeError("curve/library-override", `${key}: 引用曲线库时不能再写 points（控制点属于曲线身份）`, {
      key,
    });
  }
  if (override["segments"] !== undefined || override["start"] !== undefined) {
    throw new SceneBakeError("curve/library-override", `${key}: 引用曲线库时不能再写 start / segments（段结构属于曲线身份）`, {
      key,
    });
  }
  const samples = override["samples"] === undefined ? librarySpec.samples : Math.round(Number(override["samples"]));
  if (!Number.isFinite(samples) || samples < 2 || samples > 64) {
    throw new SceneBakeError("curve/param-invalid", `${key}.samples: 采样数必须在 [2,64]，实际 ${String(override["samples"])}`, {
      key,
    });
  }
  const kind = override["kind"] === undefined ? librarySpec.kind : String(override["kind"]);
  if (kind !== "monotone" && kind !== "catmull" && kind !== "bspline" && kind !== "segments") {
    throw new SceneBakeError(
      "curve/param-invalid",
      `${key}.kind: 只能是 monotone / catmull / bspline / segments，实际 ${kind}`,
      { key },
    );
  }
  if (kind !== librarySpec.kind) {
    // 换 kind 就是换曲线身份：点的含义都不一样了（插值控制点 vs 段端点）。
    throw new SceneBakeError("curve/library-override", `${key}.kind: 不能把库里的 ${librarySpec.kind} 改写成 ${kind}`, {
      key,
      libraryKind: librarySpec.kind,
    });
  }
  const arcLength = override["arcLength"] === undefined ? librarySpec.arcLength : override["arcLength"] === true;
  const maxSagitta = override["maxSagitta"] === undefined ? librarySpec.maxSagitta : Number(override["maxSagitta"]);
  if (maxSagitta !== undefined && (!Number.isFinite(maxSagitta) || maxSagitta <= 0 || maxSagitta > 0.05)) {
    throw new SceneBakeError("curve/param-invalid", `${key}.maxSagitta: 必须在 (0,0.05] 米内`, { key });
  }
  return {
    ...librarySpec,
    kind: kind as CurveSpec["kind"],
    samples,
    arcLength,
    ...(maxSagitta === undefined ? {} : { maxSagitta }),
  };
}

/** 把一条 curve spec 采成 `[x,y,z]` 点列（脊线只接受三维）。 */
function spineFromSpec(spec: CurveSpec, key: string): [number, number, number][] {
  // 段结构（`kind: "segments"`）自己声明了连续性要求时，在**采样之前**判：
  // 折了就是配方写错了，交一张缝上的网格比报错更糟（缝会被当成造型问题查半天）。
  if (spec.kind === "segments" && spec.continuity !== undefined) {
    const { violations, joints } = checkContinuity(
      {
        start: spec.start ?? [],
        segments: spec.segments ?? [],
        samples: spec.samples,
        continuity: spec.continuity,
      },
      key,
    );
    if (violations.length > 0) {
      throw new SceneBakeError("curve/continuity", `${key}: ${violations[0]!.reason}`, {
        key,
        declared: spec.continuity,
        violations,
        joints: joints.length,
      });
    }
  }
  const rows = sampleCurve(spec);
  if (rows[0]!.length !== 3) {
    throw new SceneBakeError(
      "curve/param-invalid",
      `${key}: 脊线需要三维点 [x,y,z]，实际每行 ${rows[0]!.length} 个分量`,
      { key, width: rows[0]!.length },
    );
  }
  return rows.map((row) => [row[0]!, row[1]!, row[2]!] as [number, number, number]);
}

/**
 * 展开所有「对象形态」的 `spine`。
 *
 * 同时校验 `radii`：脊线从 N 个控制点变成 M 个站点后，若 `radii` 是数组且长度对不上，
 * 下游会报一句「长度不匹配」，看不出根因是曲线采样。这里直接给出「samples 改了多少」的提示。
 */
export function expandCurveSpines(decl: SceneDecl, curves?: unknown): CurveSpineResult {
  const librarySource = curves === undefined ? (decl as { curves?: unknown }).curves : curves;
  const library =
    librarySource && typeof librarySource === "object" && !Array.isArray(librarySource)
      ? (librarySource as Record<string, unknown>)
      : {};
  const entries: CurveSpineReport["entries"][number][] = [];
  let spines = 0;

  const nodes = (decl.nodes ?? []).map((node) => {
    const params = paramsOf(node);
    if (!params) return node;
    const raw = params["spine"];
    if (!raw || typeof raw !== "object" || Array.isArray(raw)) return node;
    const key = `node.${String((node as { id?: unknown }).id ?? "?")}.spine`;
    const override = raw as Params;

    // 先判库引用：`{curve: "名"}` 没有 points，走 readCurveSpec 会被判成「点不够」，
    // 报错信息会指错方向（用户以为写错点，其实只是引用了库）。
    const curveName = override["curve"];
    const usesLibrary = typeof curveName === "string" && curveName.length > 0 && override["points"] === undefined;

    let spec: CurveSpec;
    if (usesLibrary) {
      const libraryValue = library[curveName as string];
      if (libraryValue === undefined) {
        throw new SceneBakeError("curve/library-missing", `${key}: 曲线库没有 "${String(curveName)}"`, {
          key,
          curve: curveName,
          available: Object.keys(library),
        });
      }
      const librarySpec = readCurveSpec(libraryValue, `curves.${String(curveName)}`);
      if (librarySpec === null) {
        throw new SceneBakeError("curve/library-invalid", `curves.${String(curveName)}: 必须是 {points, samples} 对象`, {
          curve: curveName,
        });
      }
      spec = mergeSpec(librarySpec, override, key);
    } else {
      const inline = readCurveSpec(raw, key);
      if (inline === null) {
        throw new SceneBakeError("curve/param-invalid", `${key}: 对象形态必须写 points 或 curve 引用`, { key });
      }
      spec = inline;
    }
    const resolvedSpec: CurveSpec = spec;
    const spine = spineFromSpec(resolvedSpec, key);
    const radii = params["radii"];
    if (Array.isArray(radii) && radii.length !== spine.length) {
      throw new SceneBakeError(
        "curve/radii-mismatch",
        `${key}: curves 采出 ${spine.length} 站，但 radii 写了 ${radii.length} 项；把 radii 写成单个数，或按 samples 重排`,
        { key, samples: resolvedSpec.samples, stations: spine.length, radii: radii.length },
      );
    }

    spines += 1;
    const jointReports =
      resolvedSpec.kind === "segments"
        ? analyzeJoints(
            { start: resolvedSpec.start ?? [], segments: resolvedSpec.segments ?? [], samples: resolvedSpec.samples },
            key,
          )
        : null;
    entries.push({
      id: String((node as { id?: unknown }).id ?? "?"),
      curve: typeof curveName === "string" && curveName.length > 0 ? curveName : "inline",
      kind: resolvedSpec.kind,
      samples: resolvedSpec.samples,
      arcLength: resolvedSpec.arcLength,
      ...(jointReports === null
        ? {}
        : {
            joints: jointReports.length,
            maxJointAngleDeg:
              jointReports.length === 0
                ? 0
                : Math.max(...jointReports.map((joint) => joint.angleDeg)),
          }),
      ...(resolvedSpec.continuity === undefined ? {} : { continuity: resolvedSpec.continuity }),
    });

    return { ...(node as object), params: { ...params, spine } } as unknown as SceneDecl["nodes"][number];
  });

  return {
    decl: { ...decl, nodes },
    report: { spines, library: Object.keys(library).length, entries },
  };
}

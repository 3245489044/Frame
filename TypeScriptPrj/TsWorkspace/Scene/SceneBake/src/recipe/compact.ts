/**
 * 紧凑配方（scene-recipe/compact）：
 *
 * 同一个 `SceneDecl` 里，节点 id / loc / matrix 三份键值把「位置、尺寸、材质」
 * 重复抄了三遍。单件配方几十个节点时，这些重复比几何本身还大。
 *
 * 紧凑形态只保留一份数据：
 * - `parts` 行数组，按 kind 决定列序；默认 kind 是 crate。
 * - 材质表一行一个材质，节点用材质下标引用。
 * - 预算用 `[maxTriangles, maxMeshes, minCoverage, maxFileBytes?]`。
 * - `repeat` 可用 `pos/size/bevel/m` 平铺字段。
 *
 * `parts` 的每一行可以是数组（一个字面零件），也可以是对象（一条阵列规则）：
 *
 * ```json
 * {"k": "c", "s": [0.17, 0.09, 0.3033], "b": 0.006, "m": 1,
 *  "pat": {"type": "grid", "count": [6, 6, 3], "origin": [-0.5, 0.185, -0.3333],
 *          "step": [[0, 0.095, 0], [0.2, 0, 0], [0, 0, 0.3333]]}}
 * ```
 *
 * 阵列行与字面行共用一个序号：展开出几个节点就占几个序号，因此把「108 块砖」
 * 收成一条规则时，后续零件的 id 与原来逐字一致（产物字节不变的前提）。
 *
 * `pat.type` 与 SceneFramework 的 `expandPattern` 同义：`line`（count/step）、
 * `grid`（count[]/step[] 1–3 维，可 `stagger`）、`series`（from/to）、
 * `ring`（radius/plane/phase/arc）、`helix`（ring + rise）。公共字段 `origin/rot/scale`，
 * `spin:"none"` 可关掉环向自转；阵列字段只允许 `@var.*`（`@node.*`/`@loc.*` 会报错），
 * 位置按 1 µm 量化，避免 `origin + step*i` 的浮点尾差进入哈希。
 *
 * 装载期一次性还原成标准 `SceneDecl`，后续 derive / plan / bake 完全不变。
 * 这里只做「结构搬运」，不解公式；表达式仍交给 derive 层。
 */

import type { MaterialDecl, RepeatDecl, SceneBudget, SceneRecipe, Vec3Tuple } from "./schema.js";
import type { PatternDecl, PatternPlacement, SceneDecl } from "scene-framework";
import { PatternError, expandPattern, ROW_KIND_SCHEMA, rowExtraFields, surfacePresetAllowedForFamily } from "scene-framework";
import { SceneBakeError } from "../errors.js";
import { evaluateVariableExpression } from "./derive.js";

/** 表面预设的紧凑代号：配方里只写一个数字，装载期还原成完整预设名。 */
export const COMPACT_SURFACE_CODES: Readonly<Record<number, string>> = {
  0: "", // 无 surface
  1: "concrete",
  2: "brushed_metal",
  3: "scratch_paint",
  4: "wood",
  5: "weathered_wood",
  6: "rubber",
  7: "fabric",
};

/** 常见 90° 旋转用代号，避免把 1.5707963267948966 写进每一行。 */
export const COMPACT_ROT_CODES: Readonly<Record<number, Vec3Tuple>> = {
  0: [0, 0, 0],
  1: [0, 0, Math.PI / 2],
  2: [Math.PI / 2, 0, 0],
  3: [0, Math.PI / 2, 0],
  4: [0, 0, -Math.PI / 2],
  5: [-Math.PI / 2, 0, 0],
  6: [0, -Math.PI / 2, 0],
};

const KIND_BY_CODE: Readonly<Record<string, string>> = {
  c: "crate",
  w: "wall",
  p: "pillar",
  l: "lathe",
  t: "pipe",
  e: "ellipsoid",
  x: "extrude",
  s: "sweep",
  f: "floor",
  n: "panel",
  r: "strandAlong",
  q: "quadTopology",
  h: "patchLayout",
  g: "paramGrid",
  z: "solidSet",
};

interface CompactRaw {
  readonly parts?: readonly unknown[];
  readonly repeat?: readonly unknown[];
  readonly materials?: readonly unknown[];
  readonly budget?: unknown;
  readonly vars?: Record<string, number>;
  readonly locs?: Record<string, unknown>;
  readonly anchors?: readonly unknown[];
  readonly cols?: readonly unknown[];
  readonly pal?: string;
  readonly [key: string]: unknown;
}

export function isCompactRecipe(value: unknown): value is CompactRaw {
  return Boolean(value) && typeof value === "object" && Array.isArray((value as CompactRaw).parts);
}

function fail(code: string, message: string, detail?: Record<string, unknown>): never {
  throw new SceneBakeError(code, message, detail);
}

function asRows(value: unknown, label: string): unknown[] {
  if (!Array.isArray(value)) fail("recipe/compact-invalid", `${label} 必须是数组`);
  return value as unknown[];
}

function readVec(value: unknown, label: string): unknown[] {
  if (!Array.isArray(value) || value.length !== 3) {
    fail("recipe/compact-invalid", `${label} 必须是长度 3 的数组`, { value });
  }
  return value as unknown[];
}

function readNumber(value: unknown, label: string): number {
  if (typeof value !== "number" || !Number.isFinite(value)) {
    fail("recipe/compact-invalid", `${label} 必须是有限数字`, { value });
  }
  return value;
}

function readMaterialId(value: unknown, materials: readonly MaterialDecl[], label: string): string {
  if (typeof value === "number") {
    const material = materials[value];
    if (!material) {
      fail("recipe/compact-material-missing", `${label} 引用了不存在的材质下标 ${value}`, {
        index: value,
        count: materials.length,
      });
    }
    return material.id;
  }
  if (typeof value === "string" && value.length > 0) return value;
  fail("recipe/compact-invalid", `${label} 必须是材质下标或材质 id`, { value });
}

function decodeRot(value: unknown): Vec3Tuple | unknown[] | undefined {
  if (value === undefined) return undefined;
  if (typeof value === "number") {
    const rot = COMPACT_ROT_CODES[value];
    if (!rot) fail("recipe/compact-invalid", `未知旋转代号 ${value}`, { code: value });
    return rot;
  }
  if (Array.isArray(value) && value.length === 3) return value;
  fail("recipe/compact-invalid", "rot 必须是旋转代号或长度 3 的数组", { value });
}

function isPlainObject(value: unknown): value is Record<string, unknown> {
  return typeof value === "object" && value !== null && !Array.isArray(value);
}

function materialDecl(row: unknown, index: number): MaterialDecl {
  if (!Array.isArray(row)) fail("recipe/compact-invalid", `materials[${index}] 必须是数组`);
  const [id, baseColor, roughness, metalness, surfaceCode, fifth, sixth] = row as unknown[];
  if (typeof id !== "string" || id.length === 0) {
    fail("recipe/compact-invalid", `materials[${index}][0] 必须是材质 id`);
  }
  const colors = readVec(baseColor, `materials[${index}].baseColor`) as Vec3Tuple;
  // 第 6 位：数组 = emissive，普通对象 = 程序化尾段（无 emissive 时尾段直接占第 6 位）。
  let emissive: unknown;
  let tail: Record<string, unknown> | undefined;
  if (Array.isArray(fifth)) {
    emissive = fifth;
    if (isPlainObject(sixth)) tail = sixth;
  } else if (isPlainObject(fifth)) {
    tail = fifth;
  }
  // 尾段对象可同时携带 family（族声明，用于相容校验）与 optical（光学行为声明）；
  // 其余键仍按程序化尾段透传，旧 SceneBake 忽略未知键的行为不变。
  const family = typeof tail?.["family"] === "string" ? (tail["family"] as string) : undefined;
  const rawOptical = isPlainObject(tail?.["optical"]) ? (tail["optical"] as Record<string, unknown>) : undefined;
  if (rawOptical && typeof rawOptical["class"] !== "string") {
    fail("recipe/compact-invalid", `materials[${index}].optical.class 必须是光学类字符串`, { value: rawOptical["class"] });
  }
  let procedural: MaterialDecl["procedural"];
  if (tail) {
    const { family: _f, optical: _o, ...rest } = tail;
    if (Object.keys(rest).length > 0) procedural = rest as MaterialDecl["procedural"];
  }
  const surface = typeof surfaceCode === "string"
    ? surfaceCode
    : typeof surfaceCode === "number" && surfaceCode !== 0
      ? COMPACT_SURFACE_CODES[surfaceCode]
      : "";
  if (typeof surfaceCode === "number" && surfaceCode !== 0 && !surface) {
    fail("recipe/compact-invalid", `materials[${index}].surface 代号未知: ${surfaceCode}`);
  }
  if (surfaceCode !== undefined && typeof surfaceCode !== "number" && typeof surfaceCode !== "string") {
    fail("recipe/compact-invalid", `materials[${index}].surface 必须是代号或预设名`);
  }
  // mat.optical_surface_match：声明了族时，表面预设必须落在族白名单内（glass 只能 glass_smooth）。
  if (family && surface && !surfacePresetAllowedForFamily(family, surface)) {
    fail("recipe/surface-family-mismatch", `materials[${index}].${id}: 表面 ${surface} 与族 ${family} 不相容`, {
      material: id,
      family,
      surface,
    });
  }
  return {
    id,
    kind: "standard",
    baseColor: colors,
    roughness: readNumber(roughness, `materials[${index}].roughness`),
    metalness: readNumber(metalness, `materials[${index}].metalness`),
    ...(emissive ? { emissive: readVec(emissive, `materials[${index}].emissive`) as Vec3Tuple } : {}),
    ...(surface ? { surface: { preset: surface, params: { baseColor: colors } } } : {}),
    ...(procedural ? { procedural } : {}),
    ...(rawOptical ? { optical: rawOptical as unknown as MaterialDecl["optical"] } : {}),
  };
}

function compactBudget(value: unknown): SceneBudget | undefined {
  if (value === undefined) return undefined;
  if (Array.isArray(value)) {
    const [maxTriangles, maxMeshes, minCoverage, maxFileBytes, views] = value as unknown[];
    return {
      ...(maxTriangles !== undefined ? { maxTriangles: readNumber(maxTriangles, "budget[0]") } : {}),
      ...(maxMeshes !== undefined ? { maxMeshes: readNumber(maxMeshes, "budget[1]") } : {}),
      ...(minCoverage !== undefined ? { preview: { minCoverage: readNumber(minCoverage, "budget[2]") } } : {}),
      ...(maxFileBytes !== undefined ? { maxFileBytes: readNumber(maxFileBytes, "budget[3]") } : {}),
      ...(Array.isArray(views) ? {
        preview: {
          minCoverage: minCoverage !== undefined ? readNumber(minCoverage, "budget[2]") : 0.1,
          views,
        },
      } : {}),
    };
  }
  if (typeof value === "object") return value as SceneBudget;
  fail("recipe/compact-invalid", "budget 必须是数组或对象", { value });
}

function compactRepeat(
  value: unknown,
  index: number,
  materials: readonly MaterialDecl[],
): RepeatDecl {
  if (!value || typeof value !== "object" || Array.isArray(value)) {
    fail("recipe/compact-invalid", `repeat[${index}] 必须是对象`);
  }
  const row = value as Record<string, unknown>;
  const kindCode = typeof row["k"] === "string" ? row["k"] : "c";
  const kind = KIND_BY_CODE[kindCode] ?? kindCode;
  const loops = row["l"] ?? row["loops"];
  if (!loops || typeof loops !== "object") {
    fail("recipe/compact-invalid", `repeat[${index}].loops 必须是对象`);
  }
  const id = row["i"] ?? row["id"] ??
    `r${index}_${Object.keys(loops as Record<string, unknown>).map((dim) => `{${dim}}`).join("_")}`;
  if (typeof id !== "string" || id.length === 0) {
    fail("recipe/compact-invalid", `repeat[${index}].id 必须是非空字符串`);
  }
  const pos = row["p"] ?? row["pos"];
  const rot = decodeRot(row["rot"]);
  const matrix = {
    ...(pos !== undefined ? { pos } : {}),
    ...(rot !== undefined ? { rot } : {}),
    ...(row["scale"] !== undefined ? { scale: row["scale"] } : {}),
  };
  const params: Record<string, unknown> = row["params"] && typeof row["params"] === "object"
    ? { ...(row["params"] as Record<string, unknown>) }
    : {
        ...(row["s"] !== undefined ? { size: row["s"] } : row["size"] !== undefined ? { size: row["size"] } : {}),
        ...(row["b"] !== undefined ? { bevel: row["b"] } : row["bevel"] !== undefined ? { bevel: row["bevel"] } : {}),
        ...(row["radius"] !== undefined ? { radius: row["radius"] } : {}),
        ...(row["height"] !== undefined ? { height: row["height"] } : {}),
        ...(row["length"] !== undefined ? { length: row["length"] } : {}),
        ...(row["profile"] !== undefined ? { profile: row["profile"] } : {}),
        ...(row["segments"] !== undefined ? { segments: row["segments"] } : {}),
        ...(row["refine"] !== undefined ? { refine: row["refine"] } : {}),
        ...(row["thickness"] !== undefined ? { thickness: row["thickness"] } : {}),
      };
  if (row["m"] !== undefined) params["material"] = readMaterialId(row["m"], materials, `repeat[${index}].m`);
  else if (params["material"] !== undefined) {
    params["material"] = readMaterialId(params["material"], materials, `repeat[${index}].material`);
  }
  return {
    id,
    kind,
    ...(typeof row["loc"] === "string" ? { loc: row["loc"] } : {}),
    ...(Object.keys(matrix).length > 0 ? { matrix } : {}),
    ...(Object.keys(params).length > 0 ? { params } : {}),
    loops: loops as RepeatDecl["loops"],
    ...(Array.isArray(row["tags"]) ? { tags: row["tags"] as string[] } : {}),
  };
}

/** 单条阵列规则最多展开多少份：与 FW 的默认上限一致，超了让作者拆规则。 */
const PLACE_MAX = 4096;

interface PartSpec {
  readonly kind: string;
  readonly params: Record<string, unknown>;
  /** 参数段长度：rot 就在参数段之后一格。 */
  readonly baseLength: number;
}

/** 把一行零件（字面行或阵列行的合成行）解成 kind + params；下标口径与 parts 一致。 */
function decodePart(
  code: string,
  row: readonly unknown[],
  offset: number,
  label: string,
  materials: readonly MaterialDecl[],
): PartSpec {
  const kind = KIND_BY_CODE[code] ?? code;
  // 材质下标相对 offset 的位置：solidSet 无单材质（0 占位，不读取）。
  const MAT_AT: Readonly<Record<string, number>> = {
    crate: 2, wall: 2, floor: 2, pillar: 3, pipe: 3, lathe: 2, extrude: 2, sweep: 3, ellipsoid: 2,
    panel: 3, strandAlong: 2, quadTopology: 3, patchLayout: 4, paramGrid: 5, solidSet: 0,
  };
  const matAt = MAT_AT[kind] ?? 2;
  const mat = kind === "solidSet" ? null : row[offset + matAt];
  let params: Record<string, unknown>;
  let baseLength: number;

  if (kind === "crate" || kind === "wall" || kind === "floor") {
    baseLength = 4;
    const schema = kind === "wall" ? ROW_KIND_SCHEMA.w : kind === "floor" ? ROW_KIND_SCHEMA.f : ROW_KIND_SCHEMA.c;
    params = {
      size: readVec(row[offset + 1], `${label}.size`),
      bevel: typeof row[offset + 3] === "number" ? row[offset + 3] : schema.bevel,
      material: readMaterialId(mat, materials, `${label}.material`),
    };
  } else if (kind === "panel") {
    // ["n", pos, spine, sections, mi, sides, thickness, rot?, extra?]
    baseLength = 6;
    params = {
      spine: row[offset + 1],
      sections: row[offset + 2],
      sides: typeof row[offset + 4] === "number" ? row[offset + 4] : ROW_KIND_SCHEMA.n.sides,
      thickness: typeof row[offset + 5] === "number" ? row[offset + 5] : ROW_KIND_SCHEMA.n.thickness,
      material: readMaterialId(mat, materials, `${label}.material`),
    };
  } else if (kind === "strandAlong") {
    // ["r", pos, from, mi, count, length, spread, depth, width, widthEnd, thickness, bend, waveCycles, waveAmplitude, sides, stations, rot?, extra?]
    baseLength = 15;
    const d = ROW_KIND_SCHEMA.r;
    const num = (at: number, fallback: number): number => (typeof row[offset + at] === "number" ? row[offset + at] as number : fallback);
    params = {
      from: row[offset + 1],
      count: num(3, d.count),
      length: num(4, d.length),
      spread: num(5, d.spread),
      depth: num(6, d.depth),
      width: num(7, d.width),
      widthEnd: num(8, d.widthEnd),
      thickness: num(9, d.thickness),
      bend: num(10, d.bend),
      waveCycles: num(11, d.waveCycles),
      waveAmplitude: num(12, d.waveAmplitude),
      sides: num(13, d.sides),
      stations: num(14, d.stations),
      material: readMaterialId(mat, materials, `${label}.material`),
    };
  } else if (kind === "quadTopology") {
    // ["q", pos, loops, bands, mi, thickness, rot?, extra?]
    baseLength = 5;
    params = {
      loops: row[offset + 1],
      bands: row[offset + 2],
      thickness: typeof row[offset + 4] === "number" ? row[offset + 4] : ROW_KIND_SCHEMA.q.thickness,
      material: readMaterialId(mat, materials, `${label}.material`),
    };
  } else if (kind === "patchLayout") {
    // ["h", pos, curves, patches, bands, mi, thickness, rot?, extra?]
    baseLength = 6;
    params = {
      curves: row[offset + 1],
      patches: row[offset + 2],
      bands: row[offset + 3],
      thickness: typeof row[offset + 5] === "number" ? row[offset + 5] : ROW_KIND_SCHEMA.h.thickness,
      material: readMaterialId(mat, materials, `${label}.material`),
    };
  } else if (kind === "paramGrid") {
    // ["g", pos, map, holes, uLines, vLines, mi, nu, nv, thickness, rot?, extra?]
    baseLength = 9;
    params = {
      map: row[offset + 1],
      holes: row[offset + 2],
      // 紧凑行用 [] 表示「未显式给线」；builder 口径是 undefined 才按 nu/nv 等分，空数组会切出零柱网格。
      uLines: (Array.isArray(row[offset + 3]) && (row[offset + 3] as unknown[]).length > 0 ? row[offset + 3] : undefined),
      vLines: (Array.isArray(row[offset + 4]) && (row[offset + 4] as unknown[]).length > 0 ? row[offset + 4] : undefined),
      nu: typeof row[offset + 6] === "number" ? row[offset + 6] : ROW_KIND_SCHEMA.g.nu,
      nv: typeof row[offset + 7] === "number" ? row[offset + 7] : ROW_KIND_SCHEMA.g.nv,
      thickness: typeof row[offset + 8] === "number" ? row[offset + 8] : ROW_KIND_SCHEMA.g.thickness,
      material: readMaterialId(mat, materials, `${label}.material`),
    };
  } else if (kind === "solidSet") {
    // ["z", pos, buckets, parts, crease, ao, rot?, extra?]：材质桶自带材质，无单材质槽。
    baseLength = 5;
    params = {
      buckets: row[offset + 1],
      parts: row[offset + 2],
      crease: typeof row[offset + 3] === "number" ? row[offset + 3] : ROW_KIND_SCHEMA.z.crease,
      ao: row[offset + 4] ?? ROW_KIND_SCHEMA.z.ao,
    };
  } else if (kind === "pillar") {
    baseLength = 6;
    params = {
      radius: readNumber(row[offset + 1], `${label}.radius`),
      height: readNumber(row[offset + 2], `${label}.height`),
      segments: typeof row[offset + 4] === "number" ? row[offset + 4] : ROW_KIND_SCHEMA.p.segments,
      fillet: typeof row[offset + 5] === "number" ? row[offset + 5] : ROW_KIND_SCHEMA.p.fillet,
      material: readMaterialId(mat, materials, `${label}.material`),
    };
  } else if (kind === "lathe") {
    baseLength = 6;
    params = {
      profile: row[offset + 1],
      segments: typeof row[offset + 3] === "number" ? row[offset + 3] : ROW_KIND_SCHEMA.l.segments,
      // 0 是紧凑行里的缺省回落哨兵（读取器合法区间 1–6），归一为缺省，不透传 0。
      refine: row[offset + 4] === 0 ? ROW_KIND_SCHEMA.l.refine : typeof row[offset + 4] === "number" ? row[offset + 4] : ROW_KIND_SCHEMA.l.refine,
      thickness: typeof row[offset + 5] === "number" ? row[offset + 5] : ROW_KIND_SCHEMA.l.thickness,
      material: readMaterialId(mat, materials, `${label}.material`),
    };
  } else if (kind === "extrude") {
    // ["x", pos, outline, mi, depth, bevel?, rot?]：轮廓沿 +Z 挤出 depth。
    baseLength = 5;
    params = {
      outline: row[offset + 1],
      depth: typeof row[offset + 3] === "number" ? row[offset + 3] : ROW_KIND_SCHEMA.x.depth,
      bevel: typeof row[offset + 4] === "number" ? row[offset + 4] : ROW_KIND_SCHEMA.x.bevel,
      material: readMaterialId(mat, materials, `${label}.material`),
    };
  } else if (kind === "sweep") {
    // ["s", pos, spine, radii, mi, sides, refine, thick?, rot?]：脊线相对 pos。
    baseLength = 7;
    params = {
      spine: row[offset + 1],
      radii: row[offset + 2],
      sides: typeof row[offset + 4] === "number" ? row[offset + 4] : ROW_KIND_SCHEMA.s.sides,
      refine: row[offset + 5] === 0 ? ROW_KIND_SCHEMA.s.refine : typeof row[offset + 5] === "number" ? row[offset + 5] : ROW_KIND_SCHEMA.s.refine,
      thickness: typeof row[offset + 6] === "number" ? row[offset + 6] : ROW_KIND_SCHEMA.s.thickness,
      material: readMaterialId(mat, materials, `${label}.material`),
    };
  } else if (kind === "pipe") {
    // ["t", pos, r, len, mi, seg?, fillet?, rot?]：管道；槽位 5 与柱体一致 = 端部圆角 fillet。
    baseLength = 6;
    params = {
      radius: readNumber(row[offset + 1], `${label}.radius`),
      length: readNumber(row[offset + 2], `${label}.length`),
      segments: typeof row[offset + 4] === "number" ? row[offset + 4] : ROW_KIND_SCHEMA.t.segments,
      fillet: typeof row[offset + 5] === "number" ? row[offset + 5] : ROW_KIND_SCHEMA.t.fillet,
      material: readMaterialId(mat, materials, `${label}.material`),
    };
  } else {
    baseLength = 5;
    params = {
      size: readVec(row[offset + 1], `${label}.size`),
      segments: typeof row[offset + 3] === "number" ? row[offset + 3] : ROW_KIND_SCHEMA.e.segments,
      rings: typeof row[offset + 4] === "number" ? row[offset + 4] : ROW_KIND_SCHEMA.e.rings,
      material: readMaterialId(mat, materials, `${label}.material`),
    };
  }

  // 行尾 extra 字典：键 → builder 参数名由 scene-framework 的 ROW_EXTRA_SCHEMA 驱动
  // （bs→bevelSegments、bl→bulge、w→warp；其余 l/s/e 的 encodable 键同名透传）。
  // `{}` 占位保持：空对象不写任何参数。未登记键保持旧行为（忽略）。
  const extra = row[offset + baseLength + 1];
  if (extra && typeof extra === "object" && !Array.isArray(extra)) {
    const detail = extra as Record<string, unknown>;
    for (const field of rowExtraFields(code)) {
      if (detail[field.key] !== undefined) params[field.param] = detail[field.key];
    }
  }

  return { kind, params, baseLength };
}

/**
 * 阵列字段只接受 `@var.*` 表达式：`@node.*` / `@loc.*` 属于派生层，
 * 两处都求值会让同一份配方在不同阶段解出不同的数。
 */
function resolvePlaceValue(value: unknown, vars: Record<string, unknown>): unknown {
  if (typeof value === "string") {
    if (!value.includes("@")) return value;
    if (/@(?!var\.)/.test(value)) {
      fail("recipe/place-invalid", `阵列只接受 @var.* 表达式: ${value}`, { value });
    }
    try {
      return evaluateVariableExpression(value, vars);
    } catch (error) {
      throw new SceneBakeError(
        "recipe/place-invalid",
        `阵列表达式求值失败: ${value}（${error instanceof Error ? error.message : String(error)}）`,
        { value },
      );
    }
  }
  if (Array.isArray(value)) return value.map((item) => resolvePlaceValue(item, vars));
  if (value !== null && typeof value === "object") {
    const result: Record<string, unknown> = {};
    for (const [key, item] of Object.entries(value as Record<string, unknown>)) {
      result[key] = resolvePlaceValue(item, vars);
    }
    return result;
  }
  return value;
}
/** 字面零件行的位置/尺寸/材质槽在展开前先过一遍 @var 表达式（与阵列行同一套求值）。 */
function resolveRowValues(row: unknown[], vars: Record<string, unknown> | undefined): unknown[] {
  if (!vars) return row;
  return row.map((cell) => resolvePlaceValue(cell, vars));
}

interface PlaceSpec {
  readonly code: string;
  readonly kind: string;
  readonly params: Record<string, unknown>;
  readonly pattern: PatternDecl;
  readonly prefix?: string;
  readonly tags?: string[];
}

/** 把一条阵列行解成「零件 + 阵列」；零件字段与 parts 行同名，阵列在 `pat` 里。 */
function compactPlaceSpec(
  row: Record<string, unknown>,
  index: number,
  materials: readonly MaterialDecl[],
  vars: Record<string, number>,
): PlaceSpec {
  const rawCode = row["k"] ?? row["kind"];
  const code = typeof rawCode === "string" ? rawCode : "c";
  if (!KIND_BY_CODE[code]) {
    fail("recipe/place-invalid", `parts[${index}].k 未知: ${code}（可用 ${Object.keys(KIND_BY_CODE).join(" / ")}）`, { code });
  }
  const mat = row["m"] ?? row["material"] ?? 0;
  const zero = [0, 0, 0];
  let synthetic: unknown[];
  if (code === "p") {
    synthetic = [code, zero, row["r"] ?? row["radius"], row["h"] ?? row["height"], mat, row["seg"] ?? row["segments"], row["fil"] ?? row["fillet"]];
  } else if (code === "l") {
    synthetic = [code, zero, row["profile"], mat, row["seg"] ?? row["segments"], row["refine"] ?? ROW_KIND_SCHEMA.l.refine, row["thickness"] ?? ROW_KIND_SCHEMA.l.thickness];
  } else if (code === "t") {
    synthetic = [code, zero, row["r"] ?? row["radius"], row["len"] ?? row["length"], mat, row["seg"] ?? row["segments"], row["fil"] ?? row["fillet"] ?? ROW_KIND_SCHEMA.t.fillet];
  } else if (code === "e") {
    synthetic = [code, zero, row["s"] ?? row["size"], mat, row["seg"] ?? row["segments"], row["rings"] ?? ROW_KIND_SCHEMA.e.rings];
  } else if (code === "f") {
    synthetic = [code, zero, row["s"] ?? row["size"], mat, row["b"] ?? row["bevel"] ?? ROW_KIND_SCHEMA.f.bevel];
  } else if (code === "n") {
    synthetic = [code, zero, row["spine"], row["sections"], mat, row["sides"] ?? ROW_KIND_SCHEMA.n.sides, row["thickness"] ?? ROW_KIND_SCHEMA.n.thickness];
  } else if (code === "r") {
    const d = ROW_KIND_SCHEMA.r;
    synthetic = [
      code, zero, row["from"] ?? zero, mat,
      row["count"] ?? d.count, row["length"] ?? d.length, row["spread"] ?? d.spread, row["depth"] ?? d.depth,
      row["width"] ?? d.width, row["widthEnd"] ?? d.widthEnd, row["thickness"] ?? d.thickness, row["bend"] ?? d.bend,
      row["waveCycles"] ?? d.waveCycles, row["waveAmplitude"] ?? d.waveAmplitude,
      row["sides"] ?? d.sides, row["stations"] ?? d.stations,
    ];
  } else if (code === "q") {
    synthetic = [code, zero, row["loops"] ?? [], row["bands"] ?? [], mat, row["thickness"] ?? ROW_KIND_SCHEMA.q.thickness];
  } else if (code === "h") {
    synthetic = [code, zero, row["curves"] ?? [], row["patches"] ?? [], row["bands"] ?? [], mat, row["thickness"] ?? ROW_KIND_SCHEMA.h.thickness];
  } else if (code === "g") {
    const d = ROW_KIND_SCHEMA.g;
    synthetic = [code, zero, row["map"] ?? {}, row["holes"] ?? [], row["uLines"] ?? [], row["vLines"] ?? [], mat, row["nu"] ?? d.nu, row["nv"] ?? d.nv, row["thickness"] ?? d.thickness];
  } else if (code === "z") {
    const d = ROW_KIND_SCHEMA.z;
    synthetic = [code, zero, row["buckets"] ?? [], row["parts"] ?? [], row["crease"] ?? d.crease, row["ao"] ?? d.ao];
  } else {
    // crate 行在 parts 里省略代号（第 0 位直接是坐标），合成行必须同构。
    synthetic = code === "c"
      ? [zero, row["s"] ?? row["size"], mat, row["b"] ?? row["bevel"]]
      : [code, zero, row["s"] ?? row["size"], mat, row["b"] ?? row["bevel"]];
  }
  const offset = code === "c" ? 0 : 1;
  const part = decodePart(code, synthetic, offset, `parts[${index}]`, materials);
  // 阵列行平铺键里的 extra 字典字段（与行尾对象同一张表，避免两份白名单）。
  for (const field of rowExtraFields(code)) {
    if (row[field.key] !== undefined) part.params[field.param] = row[field.key];
  }

  const raw = row["pat"] ?? row["pattern"];
  if (!raw || typeof raw !== "object" || Array.isArray(raw)) {
    fail("recipe/place-invalid", `parts[${index}].pat 必须是阵列对象`, { value: raw });
  }
  const pattern = resolvePlaceValue(raw, vars) as Record<string, unknown>;
  const rot = decodeRot(row["rot"]);
  if (rot !== undefined) pattern["rot"] = rot;

  return {
    code,
    kind: part.kind,
    params: part.params,
    pattern: pattern as unknown as PatternDecl,
    ...(typeof row["i"] === "string" || typeof row["id"] === "string"
      ? { prefix: String(row["i"] ?? row["id"]) }
      : {}),
    ...(Array.isArray(row["tags"]) ? { tags: row["tags"] as string[] } : {}),
  };
}

/**
 * 把紧凑配方还原成标准配方。
 *
 * 节点 id 由「kind 代号 + 序号」生成（`c0`、`w3`），稳定且不依赖作者手写；
 * 配方仍需要按名字引用节点时，继续使用标准 `decl`，不要用紧凑格式。
 */
export function expandCompactRecipe(raw: CompactRaw, fallbackId: string): SceneRecipe {
  const materials = asRows(raw.materials ?? [], "materials").map(materialDecl);
  const parts = asRows(raw.parts, "parts");
  const matrix: Record<string, Record<string, unknown>> = {};
  const locs: Record<string, { at: string }> = {};
  const nodes: SceneDecl["nodes"][number][] = [];

  if (raw.locs !== undefined) {
    if (!raw.locs || typeof raw.locs !== "object" || Array.isArray(raw.locs)) {
      fail("recipe/compact-invalid", "locs 必须是对象");
    }
    for (const [name, value] of Object.entries(raw.locs)) {
      if (!Array.isArray(value) || value.length < 3 || value.length > 4) {
        fail("recipe/compact-invalid", `locs.${name} 必须是 [x,y,z] 或 [x,y,z,yaw]`, { value });
      }
      const pos = value.slice(0, 3);
      const yaw = value.length === 4 ? readNumber(value[3], `locs.${name}.yaw`) : undefined;
      matrix[`m.${name}`] = { pos, ...(yaw !== undefined ? { rot: [0, yaw, 0] } : {}) };
      locs[name] = { at: `m.${name}` };
    }
  }

  // 序号按「展开出的节点」递增，而不是按「行」递增：把 108 块砖收成一条阵列规则后，
  // 后续零件的 id 与原来逐个写坐标时完全一致，产物字节才可能逐位不变。
  let nodeOrdinal = 0;

  parts.forEach((value, index) => {
    if (value && typeof value === "object" && !Array.isArray(value)) {
      const spec = compactPlaceSpec(value as Record<string, unknown>, index, materials, raw.vars ?? {});
      let placements: PatternPlacement[];
      try {
        placements = expandPattern(spec.pattern, { maxPlacements: PLACE_MAX });
      } catch (error) {
        if (error instanceof PatternError) {
          fail("recipe/place-invalid", `parts[${index}]: ${error.message}`, {
            code: error.code,
            detail: error.detail,
          });
        }
        throw error;
      }
      placements.forEach((placement, k) => {
        const id = spec.prefix ? `${spec.prefix}_${k}` : `${spec.code}${nodeOrdinal}`;
        nodeOrdinal += 1;
        if (locs[id] !== undefined || matrix[`m.${id}`] !== undefined) {
          fail("recipe/place-invalid", `parts[${index}] 展开出重复节点 id: ${id}`, { id });
        }
        const transform: Record<string, unknown> = { pos: placement.position };
        if (placement.rotation[0] !== 0 || placement.rotation[1] !== 0 || placement.rotation[2] !== 0) {
          transform["rot"] = [...placement.rotation];
        }
        if (placement.scale !== 1) {
          transform["scale"] = [placement.scale, placement.scale, placement.scale];
        }
        matrix[`m.${id}`] = transform;
        locs[id] = { at: `m.${id}` };
        nodes.push({
          id,
          loc: id,
          kind: spec.kind,
          params: { ...spec.params },
          ...(spec.tags ? { tags: [...spec.tags] } : {}),
        });
      });
      return;
    }

    const rawRow = asRows(value, `parts[${index}]`);
    const row = resolveRowValues(rawRow, raw.vars);
    const first = row[0];
    const code = typeof first === "string" && KIND_BY_CODE[first] ? first : "c";
    const offset = code === "c" ? 0 : 1;
    const pos = row[offset];
    const atLoc = typeof pos === "string";
    if (atLoc && !locs[pos]) {
      fail("recipe/compact-invalid", `parts[${index}] 引用了未声明的 loc: ${pos}`, { loc: pos });
    }
    const part = decodePart(code, row, offset, `parts[${index}]`, materials);
    const id = atLoc ? pos : `${code}${nodeOrdinal}`;
    nodeOrdinal += 1;
    const rot = decodeRot(row[offset + part.baseLength]);
    if (!atLoc) {
      matrix[`m.${id}`] = { pos, ...(rot !== undefined ? { rot } : {}) };
      locs[id] = { at: `m.${id}` };
    }
    nodes.push({ id, loc: id, kind: part.kind, params: part.params });
  });

  if (raw.cols !== undefined) {
    for (const [index, value] of asRows(raw.cols, "cols").entries()) {
      const row = resolveRowValues(asRows(value, `cols[${index}]`), raw.vars);
      const nodeId = typeof row[0] === "string" ? row[0] : "";
      const node = nodes.find((item) => item.id === nodeId);
      if (!node) fail("recipe/compact-invalid", `cols[${index}] 引用了不存在的节点: ${nodeId}`, { nodeId });
      node.collider = { size: readVec(row[1], `cols[${index}].size`) as Vec3Tuple };
    }
  }

  const anchors: NonNullable<SceneDecl["anchors"]>[number][] = [];
  if (raw.anchors !== undefined) {
    for (const [index, value] of asRows(raw.anchors, "anchors").entries()) {
      const row = asRows(value, `anchors[${index}]`);
      if (typeof row[0] !== "string" || typeof row[1] !== "string") {
        fail("recipe/compact-invalid", `anchors[${index}] 必须是 [id, loc, kind?]`);
      }
      if (!locs[row[1]]) {
        fail("recipe/compact-invalid", `anchors[${index}] 引用了未声明的 loc: ${row[1]}`, { loc: row[1] });
      }
      anchors.push({
        id: row[0],
        loc: row[1],
        ...(typeof row[2] === "string" ? { kind: row[2] } : {}),
      });
    }
  }

  const repeat = Array.isArray(raw.repeat)
    ? raw.repeat.map((item, index) => compactRepeat(item, index, materials))
    : undefined;

  const budget = compactBudget(raw.budget);
  // 材质集中库条目在 compact 形态下原样透传：装载期把库条目补进材质声明，generic
  // 表面描述符挂在库条目上，不挤紧凑行尾槽。
  const materialLibrary = Array.isArray(raw.materialLibrary) ? [...raw.materialLibrary] : undefined;
  return {
    schema: "scene-recipe/v1",
    id: fallbackId,
    ...(typeof raw["seed"] === "number" ? { seed: raw["seed"] } : {}),
    ...(raw["scope"] === "scene" ? { scope: "scene" as const } : {}),
    ...(typeof raw["profile"] === "string" ? { profile: raw["profile"] } : {}),
    ...(raw.vars ? { vars: raw.vars } : {}),
    decl: { id: fallbackId, version: 1, matrix, locs, nodes, anchors },
    ...(repeat ? { repeat } : {}),
    ...(materials.length > 0 ? { materials } : {}),
    ...(materialLibrary ? { materialLibrary } : {}),
    ...(budget ? { budget } : {}),
  };
}




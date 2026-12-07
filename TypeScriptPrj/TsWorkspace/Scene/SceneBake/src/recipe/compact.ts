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
 * 装载期一次性还原成标准 `SceneDecl`，后续 derive / plan / bake 完全不变。
 * 这里只做「结构搬运」，不解公式；表达式仍交给 derive 层。
 */

import type { MaterialDecl, RepeatDecl, SceneBudget, SceneRecipe, Vec3Tuple } from "./schema.js";
import type { SceneDecl } from "scene-framework";
import { SceneBakeError } from "../errors.js";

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
};

interface CompactRaw {
  readonly parts?: readonly unknown[];
  readonly repeat?: readonly unknown[];
  readonly materials?: readonly unknown[];
  readonly budget?: unknown;
  readonly vars?: Record<string, number>;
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

function materialDecl(row: unknown, index: number): MaterialDecl {
  if (!Array.isArray(row)) fail("recipe/compact-invalid", `materials[${index}] 必须是数组`);
  const [id, baseColor, roughness, metalness, surfaceCode, emissive] = row as unknown[];
  if (typeof id !== "string" || id.length === 0) {
    fail("recipe/compact-invalid", `materials[${index}][0] 必须是材质 id`);
  }
  const colors = readVec(baseColor, `materials[${index}].baseColor`) as Vec3Tuple;
  const surface = typeof surfaceCode === "number" && surfaceCode !== 0 ? COMPACT_SURFACE_CODES[surfaceCode] : "";
  if (typeof surfaceCode === "number" && surfaceCode !== 0 && !surface) {
    fail("recipe/compact-invalid", `materials[${index}].surface 代号未知: ${surfaceCode}`);
  }
  return {
    id,
    kind: "standard",
    baseColor: colors,
    roughness: readNumber(roughness, `materials[${index}].roughness`),
    metalness: readNumber(metalness, `materials[${index}].metalness`),
    ...(emissive ? { emissive: readVec(emissive, `materials[${index}].emissive`) as Vec3Tuple } : {}),
    ...(surface ? { surface: { preset: surface, params: { baseColor: colors } } } : {}),
  };
}

function compactBudget(value: unknown): SceneBudget | undefined {
  if (value === undefined) return undefined;
  if (Array.isArray(value)) {
    const [maxTriangles, maxMeshes, minCoverage, maxFileBytes] = value as unknown[];
    return {
      ...(maxTriangles !== undefined ? { maxTriangles: readNumber(maxTriangles, "budget[0]") } : {}),
      ...(maxMeshes !== undefined ? { maxMeshes: readNumber(maxMeshes, "budget[1]") } : {}),
      ...(minCoverage !== undefined ? { preview: { minCoverage: readNumber(minCoverage, "budget[2]") } } : {}),
      ...(maxFileBytes !== undefined ? { maxFileBytes: readNumber(maxFileBytes, "budget[3]") } : {}),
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
  if (typeof row["id"] !== "string" || row["id"].length === 0) {
    fail("recipe/compact-invalid", `repeat[${index}].id 必须是非空字符串`);
  }
  if (!row["loops"] || typeof row["loops"] !== "object") {
    fail("recipe/compact-invalid", `repeat[${index}].loops 必须是对象`);
  }
  const pos = row["pos"];
  const rot = decodeRot(row["rot"]);
  const matrix = {
    ...(pos !== undefined ? { pos } : {}),
    ...(rot !== undefined ? { rot } : {}),
    ...(row["scale"] !== undefined ? { scale: row["scale"] } : {}),
  };
  const params = row["params"] && typeof row["params"] === "object"
    ? { ...(row["params"] as Record<string, unknown>) }
    : {
        ...(row["size"] !== undefined ? { size: row["size"] } : {}),
        ...(row["bevel"] !== undefined ? { bevel: row["bevel"] } : {}),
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
    id: row["id"],
    kind,
    ...(typeof row["loc"] === "string" ? { loc: row["loc"] } : {}),
    ...(Object.keys(matrix).length > 0 ? { matrix } : {}),
    ...(Object.keys(params).length > 0 ? { params } : {}),
    loops: row["loops"] as RepeatDecl["loops"],
    ...(Array.isArray(row["tags"]) ? { tags: row["tags"] as string[] } : {}),
  };
}

/**
 * 把紧凑配方还原成标准配方。
 *
 * 节点 id 由「kind 代号 + 行号」生成（`c0`、`w3`），稳定且不依赖作者手写；
 * 配方仍需要按名字引用节点时，继续使用标准 `decl`，不要用紧凑格式。
 */
export function expandCompactRecipe(raw: CompactRaw, fallbackId: string): SceneRecipe {
  const materials = asRows(raw.materials ?? [], "materials").map(materialDecl);
  const parts = asRows(raw.parts, "parts");
  const matrix: Record<string, Record<string, unknown>> = {};
  const locs: Record<string, { at: string }> = {};
  const nodes: SceneDecl["nodes"] = [];

  parts.forEach((value, index) => {
    const row = asRows(value, `parts[${index}]`);
    const first = row[0];
    const code = typeof first === "string" && KIND_BY_CODE[first] ? first : "c";
    const kind = KIND_BY_CODE[code];
    const offset = code === "c" ? 0 : 1;
    const id = `${code}${index}`;
    const pos = row[offset];
    const matAt = kind === "crate" ? 2 : kind === "pillar" || kind === "pipe" ? 3 : 2;
    const mat = row[offset + matAt];
    let params: Record<string, unknown>;
    let baseLength: number;

    if (kind === "crate" || kind === "wall") {
      baseLength = kind === "crate" ? 4 : 5;
      params = {
        size: readVec(row[offset + 1], `parts[${index}].size`),
        bevel: typeof row[offset + 3] === "number" ? row[offset + 3] : kind === "wall" ? 0.008 : 0.012,
        material: readMaterialId(mat, materials, `parts[${index}].material`),
      };
    } else if (kind === "pillar") {
      baseLength = 7;
      params = {
        radius: readNumber(row[offset + 1], `parts[${index}].radius`),
        height: readNumber(row[offset + 2], `parts[${index}].height`),
        segments: typeof row[offset + 4] === "number" ? row[offset + 4] : 16,
        fillet: typeof row[offset + 5] === "number" ? row[offset + 5] : 0,
        material: readMaterialId(mat, materials, `parts[${index}].material`),
      };
    } else if (kind === "lathe") {
      baseLength = 7;
      params = {
        profile: row[offset + 1],
        segments: typeof row[offset + 3] === "number" ? row[offset + 3] : 20,
        refine: typeof row[offset + 4] === "number" ? row[offset + 4] : 1,
        thickness: typeof row[offset + 5] === "number" ? row[offset + 5] : 0,
        material: readMaterialId(mat, materials, `parts[${index}].material`),
      };
    } else if (kind === "pipe") {
      baseLength = 7;
      params = {
        radius: readNumber(row[offset + 1], `parts[${index}].radius`),
        length: readNumber(row[offset + 2], `parts[${index}].length`),
        segments: typeof row[offset + 4] === "number" ? row[offset + 4] : 16,
        thickness: typeof row[offset + 5] === "number" ? row[offset + 5] : 0,
        material: readMaterialId(mat, materials, `parts[${index}].material`),
      };
    } else {
      baseLength = 6;
      params = {
        size: readVec(row[offset + 1], `parts[${index}].size`),
        segments: typeof row[offset + 3] === "number" ? row[offset + 3] : 16,
        rings: typeof row[offset + 4] === "number" ? row[offset + 4] : 10,
        material: readMaterialId(mat, materials, `parts[${index}].material`),
      };
    }

    const rot = decodeRot(row[offset + baseLength]);
    const transform = { pos, ...(rot !== undefined ? { rot } : {}) };
    matrix[`m.${id}`] = transform;
    locs[id] = { at: `m.${id}` };
    nodes.push({ id, loc: id, kind, params });
  });

  const repeat = Array.isArray(raw.repeat)
    ? raw.repeat.map((item, index) => compactRepeat(item, index, materials))
    : undefined;

  const budget = compactBudget(raw.budget);
  return {
    schema: "scene-recipe/v1",
    id: fallbackId,
    ...(typeof raw["seed"] === "number" ? { seed: raw["seed"] } : {}),
    ...(raw["scope"] === "scene" ? { scope: "scene" as const } : {}),
    ...(typeof raw["profile"] === "string" ? { profile: raw["profile"] } : {}),
    ...(raw.vars ? { vars: raw.vars } : {}),
    decl: { id: fallbackId, version: 1, matrix, locs, nodes, anchors: [] },
    ...(repeat ? { repeat } : {}),
    ...(materials.length > 0 ? { materials } : {}),
    ...(budget ? { budget } : {}),
  };
}

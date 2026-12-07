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

function materialDecl(row: unknown, index: number): MaterialDecl {
  if (!Array.isArray(row)) fail("recipe/compact-invalid", `materials[${index}] 必须是数组`);
  const [id, baseColor, roughness, metalness, surfaceCode, emissive] = row as unknown[];
  if (typeof id !== "string" || id.length === 0) {
    fail("recipe/compact-invalid", `materials[${index}][0] 必须是材质 id`);
  }
  const colors = readVec(baseColor, `materials[${index}].baseColor`) as Vec3Tuple;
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

  parts.forEach((value, index) => {
    const row = asRows(value, `parts[${index}]`);
    const first = row[0];
    const code = typeof first === "string" && KIND_BY_CODE[first] ? first : "c";
    const kind = KIND_BY_CODE[code];
    const offset = code === "c" ? 0 : 1;
    const pos = row[offset];
    const atLoc = typeof pos === "string";
    if (atLoc && !locs[pos]) {
      fail("recipe/compact-invalid", `parts[${index}] 引用了未声明的 loc: ${pos}`, { loc: pos });
    }
    const id = atLoc ? pos : `${code}${index}`;
    const matAt = kind === "crate" ? 2 : kind === "pillar" || kind === "pipe" ? 3 : 2;
    const mat = row[offset + matAt];
    let params: Record<string, unknown>;
    let baseLength: number;

    if (kind === "crate" || kind === "wall") {
      baseLength = 4;
      params = {
        size: readVec(row[offset + 1], `parts[${index}].size`),
        bevel: typeof row[offset + 3] === "number" ? row[offset + 3] : kind === "wall" ? 0.008 : 0.012,
        material: readMaterialId(mat, materials, `parts[${index}].material`),
      };
    } else if (kind === "pillar") {
      baseLength = 6;
      params = {
        radius: readNumber(row[offset + 1], `parts[${index}].radius`),
        height: readNumber(row[offset + 2], `parts[${index}].height`),
        segments: typeof row[offset + 4] === "number" ? row[offset + 4] : 16,
        fillet: typeof row[offset + 5] === "number" ? row[offset + 5] : 0,
        material: readMaterialId(mat, materials, `parts[${index}].material`),
      };
    } else if (kind === "lathe") {
      baseLength = 6;
      params = {
        profile: row[offset + 1],
        segments: typeof row[offset + 3] === "number" ? row[offset + 3] : 20,
        refine: typeof row[offset + 4] === "number" ? row[offset + 4] : 1,
        thickness: typeof row[offset + 5] === "number" ? row[offset + 5] : 0,
        material: readMaterialId(mat, materials, `parts[${index}].material`),
      };
    } else if (kind === "pipe") {
      baseLength = 6;
      params = {
        radius: readNumber(row[offset + 1], `parts[${index}].radius`),
        length: readNumber(row[offset + 2], `parts[${index}].length`),
        segments: typeof row[offset + 4] === "number" ? row[offset + 4] : 16,
        thickness: typeof row[offset + 5] === "number" ? row[offset + 5] : 0,
        material: readMaterialId(mat, materials, `parts[${index}].material`),
      };
    } else {
      baseLength = 5;
      params = {
        size: readVec(row[offset + 1], `parts[${index}].size`),
        segments: typeof row[offset + 3] === "number" ? row[offset + 3] : 16,
        rings: typeof row[offset + 4] === "number" ? row[offset + 4] : 10,
        material: readMaterialId(mat, materials, `parts[${index}].material`),
      };
    }

    const extra = row[offset + baseLength + 1];
    if (extra && typeof extra === "object" && !Array.isArray(extra)) {
      const detail = extra as Record<string, unknown>;
      if (typeof detail["bs"] === "number") params["bevelSegments"] = detail["bs"];
      if (typeof detail["bl"] === "number") params["bulge"] = detail["bl"];
    }

    const rot = decodeRot(row[offset + baseLength]);
    if (!atLoc) {
      matrix[`m.${id}`] = { pos, ...(rot !== undefined ? { rot } : {}) };
      locs[id] = { at: `m.${id}` };
    }
    nodes.push({ id, loc: id, kind, params });
  });

  if (raw.cols !== undefined) {
    for (const [index, value] of asRows(raw.cols, "cols").entries()) {
      const row = asRows(value, `cols[${index}]`);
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
    ...(budget ? { budget } : {}),
  };
}

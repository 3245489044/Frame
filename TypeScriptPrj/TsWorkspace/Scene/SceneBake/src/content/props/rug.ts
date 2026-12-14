/**
 * 内容道具：int.rug（方形 / 条形地毯）。
 *
 * 几何规格与运行时 `world/props/pieces.ts` 的 `buildRug` 逐项对齐：
 * 原点在底心，长度沿 +X、厚度沿 +Y、进深沿 +Z；主体薄板 + 前后两条窄包边。
 * 描述器（PartDescriptor）供 compose 装配通道直构几何；PropBuilder 把同一份描述
 * 转发射进批次，两条链路不另写几何规格。
 */

import type * as THREE from "three";
import type { PropBuilder } from "scene-framework-three";
import { bakeBox } from "../../bake/adapter.js";
import { readNumber } from "../../bake/params/readers/index.js";
import type { Vec3Tuple } from "../../recipe/schema.js";
import type {
  PartDescriptor,
  PropBuilderEntry,
  PropEmitGroup,
  PropParamSchema,
} from "./shared.js";

/** 读材质 id；缺省回落 m_default，空串 / 非字符串拒绝。 */
function readMat(params: Readonly<Record<string, unknown>>, key: string, fallback: string): string {
  const value = params[key];
  if (value === undefined) return fallback;
  if (typeof value !== "string" || value.length === 0) {
    throw new Error(`参数 ${key} 必须是非空字符串`);
  }
  return value;
}

interface RugSpec {
  readonly w: number;
  readonly d: number;
  readonly thickness: number;
  readonly material: string;
  readonly materialEdge: string;
}

function parseRug(params: Readonly<Record<string, unknown>>): RugSpec {
  const w = readNumber(params, "w", 2.4, 0.3, 10);
  const d = readNumber(params, "d", 2.4, 0.3, 10);
  const thickness = readNumber(params, "thickness", 0.012, 0.001, 0.05);
  const material = readMat(params, "material", "m_default");
  const materialEdge = readMat(params, "materialEdge", material);
  return { w, d, thickness, material, materialEdge };
}

function box(
  kind: string,
  size: readonly [number, number, number],
  offset: Vec3Tuple,
): THREE.BufferGeometry {
  const geometry = bakeBox(kind, {
    width: size[0],
    height: size[1],
    depth: size[2],
    radius: 0,
    segments: 2,
    bulge: 0,
  });
  geometry.translate(offset[0], offset[1], offset[2]);
  return geometry;
}

/** 纯几何规格：compose 装配与常规批次链路共用。 */
export const rugDescriptor: PartDescriptor = {
  kind: "int.rug",
  describe(params) {
    const { w, d, thickness, material, materialEdge } = parseRug(params);
    const edgeH = thickness + 0.002;
    const border = 0.04;
    const meshes = [
      {
        geometry: box("int.rug", [w, thickness, d], [0, thickness / 2, 0]),
        materialId: material,
      },
      {
        geometry: box("int.rug", [w, edgeH, border], [0, edgeH / 2, (d - border) / 2]),
        materialId: materialEdge,
      },
      {
        geometry: box("int.rug", [w, edgeH, border], [0, edgeH / 2, -(d - border) / 2]),
        materialId: materialEdge,
      },
    ];
    return {
      name: "int.rug",
      meshes,
      collider: {
        min: [-w / 2, 0, -d / 2],
        max: [w / 2, thickness, d / 2],
      },
    };
  },
};

const SCHEMA: PropParamSchema = {
  kind: rugDescriptor.kind,
  params: [
    { name: "w", type: "number", default: "2.4", note: "地毯长度（米，沿 X）" },
    { name: "d", type: "number", default: "2.4", note: "地毯进深（米，沿 Z）" },
    { name: "thickness", type: "number", default: "0.012", note: "地毯厚度（米）" },
    { name: "material", type: "string", default: "m_default", note: "主体织物材质 id" },
    { name: "materialEdge", type: "string", default: "同 material", note: "包边材质 id" },
  ],
};

/** 常规 decl 链路条目：把描述器几何按材质桶发射进批次。 */
export function createRugProp(emitGroup: PropEmitGroup): PropBuilderEntry {
  const builder: PropBuilder = {
    kind: SCHEMA.kind,
    build(ctx, params, object) {
      const spec = rugDescriptor.describe(params);
      const geometries = new Map<string, THREE.BufferGeometry>();
      spec.meshes.forEach((mesh, index) => geometries.set(`m${index}`, mesh.geometry));
      emitGroup(ctx, SCHEMA.kind, params, object, {
        buckets: spec.meshes.map((mesh, index) => ({ id: `m${index}`, material: mesh.materialId })),
        geometries: () => geometries,
      });
    },
  };
  return { schema: SCHEMA, builder };
}

/**
 * 内容道具：int.lamp.ceiling（双管吸顶灯）。
 *
 * 几何规格与运行时 `world/props/pieces.ts` 的 `buildCeilingLamp` 逐项对齐：
 * 原点在底心，长度沿 +X、高度沿 +Y；灯壳在上、两根灯管朝下分列 Z 两侧。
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

function readMat(params: Readonly<Record<string, unknown>>, key: string, fallback: string): string {
  const value = params[key];
  if (value === undefined) return fallback;
  if (typeof value !== "string" || value.length === 0) {
    throw new Error(`参数 ${key} 必须是非空字符串`);
  }
  return value;
}

interface LampSpec {
  readonly length: number;
  readonly material: string;
  readonly materialEmitter: string;
}

function parseLamp(params: Readonly<Record<string, unknown>>): LampSpec {
  const length = readNumber(params, "length", 1.2, 0.4, 10);
  const material = readMat(params, "material", "m_default");
  const materialEmitter = readMat(params, "materialEmitter", material);
  return { length, material, materialEmitter };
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
export const lampCeilingDescriptor: PartDescriptor = {
  kind: "int.lamp.ceiling",
  describe(params) {
    const { length, material, materialEmitter } = parseLamp(params);
    const emitterLength = Math.max(0.2, length - 0.08);
    const meshes = [
      // 灯壳（深色钢）。
      {
        geometry: box("int.lamp.ceiling", [length, 0.08, 0.2], [0, 0.1, 0]),
        materialId: material,
      },
      // 两根灯管（发光），分列 Z 两侧。
      {
        geometry: box("int.lamp.ceiling", [emitterLength, 0.04, 0.05], [0, 0.04, 0.05]),
        materialId: materialEmitter,
      },
      {
        geometry: box("int.lamp.ceiling", [emitterLength, 0.04, 0.05], [0, 0.04, -0.05]),
        materialId: materialEmitter,
      },
    ];
    return {
      name: "int.lamp.ceiling",
      meshes,
      collider: {
        min: [-length / 2, 0, -0.1],
        max: [length / 2, 0.14, 0.1],
      },
    };
  },
};

const SCHEMA: PropParamSchema = {
  kind: lampCeilingDescriptor.kind,
  params: [
    { name: "length", type: "number", default: "1.2", note: "灯具长度（米，沿 X）" },
    { name: "material", type: "string", default: "m_default", note: "灯壳材质 id" },
    { name: "materialEmitter", type: "string", default: "同 material", note: "灯管发光材质 id" },
  ],
};

/** 常规 decl 链路条目：把描述器几何按材质桶发射进批次。 */
export function createLampCeilingProp(emitGroup: PropEmitGroup): PropBuilderEntry {
  const builder: PropBuilder = {
    kind: SCHEMA.kind,
    build(ctx, params, object) {
      const spec = lampCeilingDescriptor.describe(params);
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

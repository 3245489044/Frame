/**
 * 内置通用 Props：只提供「框架级」几何原语（箱、墙、板、柱、管），
 * 目的是让管线可跑通并可被验证，而不是内容库。
 *
 * 纪律：
 * - 几何按 (kind, 参数) 缓存复用，批末统一释放；不允许每次 build 新建几何（批量会爆内存）。
 * - 未知参数不兜底：类型不符/越界直接抛，错误码稳定。
 * - 实例矩阵来自 object.matrix（ScenePlan 已反解），Props 不读声明、不重算坐标。
 */

import * as THREE from "three";
import type { ScenePlanObject } from "scene-framework";
import { type BuildContext, type PropBuilder, PropRegistry } from "scene-framework-three";
import { SceneBakeError } from "../errors.js";
import { contentHash } from "../hash.js";

export interface PropParamSchema {
  readonly kind: string;
  readonly params: readonly { name: string; type: string; default: string; note: string }[];
}

function readNumber(
  params: Readonly<Record<string, unknown>>,
  key: string,
  fallback: number,
  min: number,
  max: number,
): number {
  const value = params[key];
  if (value === undefined) return fallback;
  if (typeof value !== "number" || !Number.isFinite(value) || value < min || value > max) {
    throw new SceneBakeError(
      "props/param-invalid",
      `参数 ${key} 必须是 ${min}..${max} 的数字，实际: ${String(value)}`,
      { key, value },
    );
  }
  return value;
}

function readSize(
  params: Readonly<Record<string, unknown>>,
  key: string,
  fallback: [number, number, number],
): [number, number, number] {
  const value = params[key];
  if (value === undefined) return fallback;
  if (typeof value === "number" && Number.isFinite(value) && value > 0) return [value, value, value];
  if (Array.isArray(value) && value.length === 3) {
    const tuple = value.map((item) => Number(item));
    if (tuple.every((item) => Number.isFinite(item) && item > 0)) return [tuple[0], tuple[1], tuple[2]];
  }
  throw new SceneBakeError("props/param-invalid", `参数 ${key} 必须是正数或三元正数组`, { key, value });
}

function readMaterialId(params: Readonly<Record<string, unknown>>): string {
  const value = params["material"];
  if (value === undefined) return "m_default";
  if (typeof value !== "string" || value.length === 0) {
    throw new SceneBakeError("props/param-invalid", "参数 material 必须是非空字符串", { value });
  }
  return value;
}

interface BatchKey {
  readonly batchId: string;
  readonly paramsKey: string;
  readonly materialId: string;
}

/** 批次身份 = kind + 几何相关参数 + 材质；与实例顺序无关。 */
export function propBatchKey(kind: string, params: Readonly<Record<string, unknown>>): BatchKey {
  const geometryParams: Record<string, unknown> = {};
  for (const key of Object.keys(params)) {
    if (key === "material") continue;
    geometryParams[key] = params[key];
  }
  const paramsKey = contentHash({ kind, params: geometryParams }).slice(0, 12);
  const materialId = readMaterialId(params);
  return { paramsKey, materialId, batchId: `${kind}|${paramsKey}|${materialId}` };
}

class GeometryCache {
  private readonly map = new Map<string, THREE.BufferGeometry>();

  get(key: string, factory: () => THREE.BufferGeometry): THREE.BufferGeometry {
    const cached = this.map.get(key);
    if (cached) return cached;
    const geometry = factory();
    this.map.set(key, geometry);
    return geometry;
  }

  dispose(): void {
    for (const geometry of this.map.values()) geometry.dispose();
    this.map.clear();
  }
}

export interface BuiltinProps {
  readonly registry: PropRegistry;
  readonly kinds: readonly string[];
  readonly schemas: readonly PropParamSchema[];
  dispose(): void;
}

export function createBuiltinProps(): BuiltinProps {
  const cache = new GeometryCache();
  const registry = new PropRegistry();
  const kinds: string[] = [];
  const schemas: PropParamSchema[] = [];

  const add = (
    schema: PropParamSchema,
    build: (ctx: BuildContext, params: Readonly<Record<string, unknown>>, object: ScenePlanObject) => void,
  ): void => {
    kinds.push(schema.kind);
    schemas.push(schema);
    const builder: PropBuilder = { kind: schema.kind, build };
    registry.register(builder);
  };

  const emit = (
    ctx: BuildContext,
    kind: string,
    params: Readonly<Record<string, unknown>>,
    object: ScenePlanObject,
    geometryFor: (paramsKey: string) => THREE.BufferGeometry,
  ): void => {
    const key = propBatchKey(kind, params);
    const material = ctx.materials.require(key.materialId);
    const geometry = cache.get(`${kind}|${key.paramsKey}`, () => geometryFor(key.paramsKey));
    ctx.batches.ensure(key.batchId, { geometry, material, castShadow: true, receiveShadow: true });
    ctx.batches.add(key.batchId, object.matrix);
  };

  add(
    {
      kind: "crate",
      params: [
        { name: "size", type: "number | [x,y,z]", default: "1", note: "箱体尺寸（米）" },
        { name: "material", type: "string", default: "m_default", note: "材质 id" },
      ],
    },
    (ctx, params, object) => {
      const size = readSize(params, "size", [1, 1, 1]);
      emit(ctx, "crate", params, object, () => new THREE.BoxGeometry(size[0], size[1], size[2]));
    },
  );

  add(
    {
      kind: "wall",
      params: [
        { name: "size", type: "[width,height,thickness]", default: "[2,2,0.2]", note: "墙面尺寸" },
        { name: "material", type: "string", default: "m_default", note: "材质 id" },
      ],
    },
    (ctx, params, object) => {
      const size = readSize(params, "size", [2, 2, 0.2]);
      emit(ctx, "wall", params, object, () => new THREE.BoxGeometry(size[0], size[1], size[2]));
    },
  );

  add(
    {
      kind: "floor",
      params: [
        { name: "size", type: "[width,thickness,depth]", default: "[4,0.15,4]", note: "地板尺寸" },
        { name: "material", type: "string", default: "m_default", note: "材质 id" },
      ],
    },
    (ctx, params, object) => {
      const size = readSize(params, "size", [4, 0.15, 4]);
      emit(ctx, "floor", params, object, () => new THREE.BoxGeometry(size[0], size[1], size[2]));
    },
  );

  add(
    {
      kind: "pillar",
      params: [
        { name: "radius", type: "number", default: "0.25", note: "半径" },
        { name: "height", type: "number", default: "2.4", note: "高度" },
        { name: "segments", type: "number", default: "12", note: "圆周分段（影响三角数）" },
        { name: "material", type: "string", default: "m_default", note: "材质 id" },
      ],
    },
    (ctx, params, object) => {
      const radius = readNumber(params, "radius", 0.25, 0.001, 20);
      const height = readNumber(params, "height", 2.4, 0.001, 40);
      const segments = Math.round(readNumber(params, "segments", 12, 3, 64));
      emit(
        ctx,
        "pillar",
        params,
        object,
        () => new THREE.CylinderGeometry(radius, radius, height, segments, 1, false),
      );
    },
  );

  add(
    {
      kind: "pipe",
      params: [
        { name: "radius", type: "number", default: "0.12", note: "半径" },
        { name: "length", type: "number", default: "1.5", note: "长度" },
        { name: "segments", type: "number", default: "10", note: "圆周分段" },
        { name: "material", type: "string", default: "m_default", note: "材质 id" },
      ],
    },
    (ctx, params, object) => {
      const radius = readNumber(params, "radius", 0.12, 0.001, 10);
      const length = readNumber(params, "length", 1.5, 0.001, 40);
      const segments = Math.round(readNumber(params, "segments", 10, 3, 64));
      emit(ctx, "pipe", params, object, () => {
        // 圆柱默认沿 +Y；旋转到 +Z，便于水平铺管。
        const cylinder = new THREE.CylinderGeometry(radius, radius, length, segments, 1, false);
        cylinder.rotateX(Math.PI / 2);
        return cylinder;
      });
    },
  );

  return { registry, kinds, schemas, dispose: () => cache.dispose() };
}

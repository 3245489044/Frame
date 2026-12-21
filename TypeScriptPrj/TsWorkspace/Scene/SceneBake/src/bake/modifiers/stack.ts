/**
 * SceneBake 几何修改器栈（IR 内核 · 修饰层的落地实现）。
 *
 * 对应 Blender 的 Modifier Stack：生成器只产出基面，所有形态修饰都注册成
 * 类型化 modifier，由 `ModifierRegistry` 按规范序统一施加：
 *
 *   relief(10) → warp(20) → ripple(30) → displace(35) → solidify(40) → plates(50) → subdiv(60) → mirror(70)
 *
 * 这套规范序与迁移前 `applyShapePost` + `applyOps` + `applyMirrorParam` 的实际执行顺序
 * **逐条一致**；历史参数袋（`relief/warp/ripple/displace/thickness/plates/ops/mirror`）
 * 通过 `lowerShapePostModifiers` / `lowerEmitModifiers` 做 canonical lowering 展开成同一份栈，
 * 因此既有配方的字节输出不变。
 *
 * 新方言可以直接在节点参数里写 `modifiers: [{ op: "solidify", params: { thickness } }, ...]`，
 * 不再受「哪个 kind 支持哪个修饰」限制（只要该修饰对网格拓扑成立）。
 */

import type * as THREE from "three";
import { ModifierRegistry, type ModifierDecl } from "scene-framework";
import { SceneBakeError } from "../../errors.js";
import { mirrorGeometry } from "../../content/props/mirrorGeometry.js";
import { MIRROR_PARAM, readMirrorSpec } from "../../recipe/mirror.js";
import { readOps } from "../ops/ops.js";
import { applyRelief, type ReliefBump } from "../post/relief.js";
import { applyWarp, type WarpOptions } from "../post/warp.js";
import {
  applyDisplace,
  applyPlates,
  applyRipple,
  applyShell,
  samplerFor,
  type DisplacePresetOptions,
  type PlateOptions,
  type RippleOptions,
} from "../post/surface.js";
import { subdivideGeometry, type SubdivBoundary } from "../topology/subdiv.js";
import type { ShapePostOptions } from "../post/post.js";

/** 修改器求值上下文（进缓存键；当前只带 kind，便于诊断与未来分支）。 */
export interface ModifierContext {
  readonly kind?: string;
}

export const MODIFIERS_PARAM = "modifiers";

/** 修改器的规范序位（对外导出，供审计/文档/测试引用同一份数字）。 */
export const MODIFIER_ORDER = {
  relief: 10,
  warp: 20,
  ripple: 30,
  displace: 35,
  solidify: 40,
  plates: 50,
  subdiv: 60,
  mirror: 70,
} as const;

function record(params: Readonly<Record<string, unknown>>): Record<string, unknown> {
  return params as Record<string, unknown>;
}

/**
 * 唯一的几何修改器注册表。注册顺序无关紧要——规范序由 `order` 决定，
 * `before/after` 把历史注释里的顺序纪律写成可检查的声明。
 */
export const geometryModifiers = new ModifierRegistry<THREE.BufferGeometry, ModifierContext>();

geometryModifiers
  .define(
    {
      op: "relief",
      stage: "shape",
      order: MODIFIER_ORDER.relief,
      note: "径向浮雕（皮上起伏），必须在 warp 之前",
      legacy: {
        keys: ["relief", "reliefSpine"],
        extract: (bag) => {
          const bumps = bag["relief"] as readonly ReliefBump[] | undefined;
          const spine = bag["reliefSpine"] as readonly (readonly [number, number, number])[] | undefined;
          if (!bumps || bumps.length === 0 || spine === undefined) return undefined;
          return { bumps, spine };
        },
      },
    },
    (geometry, params) => {
      const bumps = record(params)["bumps"] as readonly ReliefBump[] | undefined;
      const spine = record(params)["spine"] as readonly (readonly [number, number, number])[] | undefined;
      if (!bumps || bumps.length === 0 || spine === undefined) return geometry;
      return applyRelief(geometry, spine, bumps);
    },
  )
  .define(
    {
      op: "warp",
      stage: "shape",
      order: MODIFIER_ORDER.warp,
      after: ["relief"],
      note: "剖面/轴向变形",
      legacy: {
        keys: ["warp"],
        extract: (bag) => {
          const options = bag["warp"] as WarpOptions | undefined;
          return options ? { options } : undefined;
        },
      },
    },
    (geometry, params) => {
      const options = record(params)["options"] as WarpOptions | undefined;
      return options ? applyWarp(geometry, options) : geometry;
    },
  )
  .define(
    {
      op: "ripple",
      stage: "shape",
      order: MODIFIER_ORDER.ripple,
      note: "沿法线的正弦位移（布褶/发绺）",
      legacy: {
        keys: ["ripple"],
        extract: (bag) => {
          const options = bag["ripple"] as RippleOptions | undefined;
          return options && options.amplitude > 0 ? { options } : undefined;
        },
      },
    },
    (geometry, params) => {
      const options = record(params)["options"] as RippleOptions | undefined;
      if (!options || !(options.amplitude > 0)) return geometry;
      return applyRipple(geometry, options);
    },
  )
  .define(
    {
      op: "displace",
      stage: "shape",
      order: MODIFIER_ORDER.displace,
      note: "高度场位移",
      legacy: {
        keys: ["displace"],
        extract: (bag) => {
          const options = bag["displace"] as DisplacePresetOptions | undefined;
          return options && options.amplitude > 0 ? { options } : undefined;
        },
      },
    },
    (geometry, params) => {
      const options = record(params)["options"] as DisplacePresetOptions | undefined;
      if (!options || !(options.amplitude > 0)) return geometry;
      const sampler = samplerFor(options.source, options.params);
      return applyDisplace(geometry, sampler, options);
    },
  )
  .define(
    {
      op: "solidify",
      stage: "shape",
      order: MODIFIER_ORDER.solidify,
      conflicts: ["plates"],
      note: "沿法线 ±t/2 成壳；与 plates 互斥（plates 是沿 V 切分壳）",
      legacy: {
        keys: ["thickness"],
        extract: (bag) => {
          if (bag["plates"]) return undefined;
          const thickness = bag["thickness"];
          return typeof thickness === "number" && thickness > 0 ? { thickness } : undefined;
        },
      },
    },
    (geometry, params) => {
      const thickness = record(params)["thickness"];
      if (typeof thickness !== "number" || !(thickness > 0)) return geometry;
      return applyShell(geometry, { thickness });
    },
  )
  .define(
    {
      op: "plates",
      stage: "shape",
      order: MODIFIER_ORDER.plates,
      conflicts: ["solidify"],
      note: "沿 V 切分成 N 片独立壳（札甲/叠甲）",
      legacy: {
        keys: ["plates"],
        extract: (bag) => {
          const options = bag["plates"] as PlateOptions | undefined;
          return options ? { options } : undefined;
        },
      },
    },
    (geometry, params) => {
      const options = record(params)["options"] as PlateOptions | undefined;
      return options ? applyPlates(geometry, options) : geometry;
    },
  )
  .define(
    {
      op: "subdiv",
      stage: "topology",
      order: MODIFIER_ORDER.subdiv,
      after: ["plates", "solidify", "ripple", "displace", "warp", "relief"],
      note: "Catmull-Clark 细分（历史 `ops.subdiv`）",
      legacy: {
        keys: ["ops"],
        extract: (bag) => {
          const ops = readOps({ ops: bag["ops"] });
          const subdiv = ops?.subdiv;
          if (!subdiv) return undefined;
          return {
            levels: subdiv.levels,
            ...(subdiv.boundary === undefined ? {} : { boundary: subdiv.boundary }),
            ...(subdiv.crease === undefined ? {} : { crease: subdiv.crease }),
          };
        },
      },
    },
    (geometry, params) => {
      const levels = record(params)["levels"] as number | undefined;
      const boundary = record(params)["boundary"] as SubdivBoundary | undefined;
      const crease = record(params)["crease"] as { angle?: number; edges?: number[] } | undefined;
      if (levels === undefined) return geometry;
      return subdivideGeometry(geometry, {
        levels,
        ...(boundary === undefined ? {} : { boundary }),
        ...(crease === undefined ? {} : { crease }),
      });
    },
  )
  .define(
    {
      op: "mirror",
      stage: "emit",
      order: MODIFIER_ORDER.mirror,
      after: ["subdiv"],
      note: "几何沿声明轴反射（翻面/法线/绕序/UV 一手性）",
      legacy: {
        keys: [MIRROR_PARAM],
        extract: (bag) => {
          const mirror = readMirrorSpec(bag[MIRROR_PARAM], "params.mirror");
          return mirror ? { axis: mirror.axis, at: mirror.at } : undefined;
        },
      },
    },
    (geometry, params) => {
      const axis = record(params)["axis"];
      const at = record(params)["at"];
      if (axis !== "x" && axis !== "y" && axis !== "z") return geometry;
      return mirrorGeometry(geometry, { axis, at: typeof at === "number" ? at : 0 });
    },
  );

/**
 * 历史 `ShapePostOptions` → 规范修改器栈（canonical lowering）。
 * 展开规则不再写在这里：每个 modifier 在自己的注册项上声明 `legacy` 适配器，
 * 由 `geometryModifiers.lowerLegacy()` 按规范序遍历收集并按同一套 normalize 排序。
 */
export function lowerShapePostModifiers(options: ShapePostOptions): ModifierDecl[] {
  return geometryModifiers.lowerLegacy(options as unknown as Readonly<Record<string, unknown>>);
}

/** 施加一份修改器栈（按规范序）。空栈直接返回原几何。 */
export function applyModifierDecls(
  geometry: THREE.BufferGeometry,
  decls: readonly ModifierDecl[],
  context: ModifierContext = {},
): THREE.BufferGeometry {
  if (decls.length === 0) return geometry;
  return geometryModifiers.apply(geometry, decls, context);
}

function isPlainObject(value: unknown): value is Record<string, unknown> {
  return typeof value === "object" && value !== null && !Array.isArray(value);
}

const EXPLICIT_MODIFIER_KEYS: ReadonlySet<string> = new Set(["id", "op", "params", "enabled"]);

/**
 * 新方言：`params.modifiers = [{ id?, op, params?, enabled? }]`。
 * 未知算子 / 拼错键 / 非数组一律在读取期显式抛错（计划期审计也复用本函数）。
 */
export function readExplicitModifiers(
  params: Readonly<Record<string, unknown>>,
  where = `params.${MODIFIERS_PARAM}`,
): ModifierDecl[] {
  const raw = params[MODIFIERS_PARAM];
  if (raw === undefined || raw === null) return [];
  if (!Array.isArray(raw)) {
    throw new SceneBakeError("modifier/param-invalid", `${where} 必须是数组 [{ op, params?, enabled? }]`, { value: raw });
  }
  const out: ModifierDecl[] = [];
  raw.forEach((item, index) => {
    const at = `${where}[${index}]`;
    if (!isPlainObject(item)) {
      throw new SceneBakeError("modifier/param-invalid", `${at} 必须是对象 { op, params?, enabled? }`, { value: item });
    }
    for (const key of Object.keys(item)) {
      if (!EXPLICIT_MODIFIER_KEYS.has(key)) {
        throw new SceneBakeError("modifier/param-invalid", `${at}: 不认识的键 "${key}"（可用 id / op / params / enabled）`, { key });
      }
    }
    const op = item["op"];
    if (typeof op !== "string" || op.length === 0) {
      throw new SceneBakeError("modifier/param-invalid", `${at}.op 必须是非空字符串`, { value: op });
    }
    if (!geometryModifiers.has(op)) {
      throw new SceneBakeError(
        "modifier/unknown-op",
        `${at}: 未知修改器 "${op}"；可用 ${geometryModifiers
          .list()
          .map((schema) => schema.op)
          .join(" / ")}`,
        { op },
      );
    }
    if (item["id"] !== undefined && (typeof item["id"] !== "string" || item["id"].length === 0)) {
      throw new SceneBakeError("modifier/param-invalid", `${at}.id 必须是非空字符串`, { value: item["id"] });
    }
    if (item["enabled"] !== undefined && typeof item["enabled"] !== "boolean") {
      throw new SceneBakeError("modifier/param-invalid", `${at}.enabled 必须是布尔`, { value: item["enabled"] });
    }
    if (item["params"] !== undefined && !isPlainObject(item["params"])) {
      throw new SceneBakeError("modifier/param-invalid", `${at}.params 必须是对象`, { value: item["params"] });
    }
    const decl: ModifierDecl = {
      op,
      ...(item["id"] === undefined ? {} : { id: item["id"] as string }),
      ...(item["enabled"] === undefined ? {} : { enabled: item["enabled"] as boolean }),
      ...(item["params"] === undefined ? {} : { params: item["params"] as Record<string, unknown> }),
    };
    out.push(decl);
  });
  return out;
}

/**
 * 发射器尾端（类型化几何建成之后）的规范修改器栈：
 *   显式 `params.modifiers`（新方言，按自身规范序）→ `ops.subdiv` → `mirror`
 *
 * `opsApplied = true`（solidSet 零件级已施加 ops）时不重复施加节点级 `ops`。
 */
export function lowerEmitModifiers(
  params: Readonly<Record<string, unknown>>,
  options: { readonly opsApplied?: boolean } = {},
): ModifierDecl[] {
  const decls: ModifierDecl[] = [...readExplicitModifiers(params)];
  // 旧方言袋：`ops`（solidSet 零件级已施加时不重复）+ `mirror`；由各 modifier 的 legacy 适配器提取。
  const legacyBag: Record<string, unknown> = { [MIRROR_PARAM]: params[MIRROR_PARAM] };
  if (options.opsApplied !== true) legacyBag["ops"] = params["ops"];
  decls.push(...geometryModifiers.lowerLegacy(legacyBag));
  return decls;
}
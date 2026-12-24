/**
 * SceneBake 几何修改器栈（IR 内核 · 修饰层的落地实现）。
 *
 * 对应 Blender 的 Modifier Stack：生成器只产出基面，所有形态修饰都注册成
 * 类型化 modifier，由 `ModifierRegistry` 按规范序统一施加：
 *
 *   relief(10) → warp(20) → ripple(30) → subdiv(34) → bevel(36) → cut(38) → deform(40) → conform(42)
 *   → displace(44) → solidify(46) → plates(48) → mirror(50) → normals(52)
 *
 * 其中 `ops` 算子栈（B0/B1）全部落成独立 modifier，并由 `legacy: { keys: ["ops"] }` 适配器从
 * 历史参数袋 `ops` 取声明——语义顺序即 `OP_STAGE_ORDER`（generate(sweep) 5 在链首）。
 * 注：B1 重排了 `MODIFIER_ORDER`（subdiv 34..normals 52），因为 B0 前 `ops` 只有 subdiv/mirror 且
 * 全库配方 `ops`/`modifiers` 采用为 0 件；迁移前后的字节确定性由 `verify_parametric` + 契约单测兜底。
 *
 * 新方言可以直接在节点参数里写 `modifiers: [{ op: "solidify", params: { thickness } }, ...]`，
 * 不再受「哪个 kind 支持哪个修饰」限制（只要该修饰对网格拓扑成立）。
 */

import type * as THREE from "three";
import { ModifierRegistry, parseModifierSelection, type ModifierDecl } from "scene-framework";
import { SceneBakeError } from "../../errors.js";
import { mirrorGeometry } from "../../content/props/mirrorGeometry.js";
import { MIRROR_PARAM, readMirrorSpec } from "../../recipe/mirror.js";
import { applySweepOp, readOps, type BevelOpDecl, type ConformOpDecl, type CutOpDecl, type DeformOpDecl, type DisplaceOpDecl, type NormalsOpDecl, type RowOpsDecl, type SweepOpDecl } from "../ops/ops.js";
import { applyBevel } from "../ops/bevel.js";
import { applyConform } from "../ops/conform.js";
import { applyCut } from "../ops/cut.js";
import { applyDeform } from "../ops/deform.js";
import { applyDisplaceOp } from "../ops/displace.js";
import { applyNormals } from "../ops/normals.js";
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
import { subdivideGeometry, type SubdivBoundary, type SubdivCage } from "../topology/subdiv.js";
import type { ShapePostOptions } from "../post/post.js";

/** 修改器求值上下文（进缓存键；当前只带 kind，便于诊断与未来分支）。 */
export interface ModifierContext {
  readonly kind?: string;
}

export const MODIFIERS_PARAM = "modifiers";

/** 修改器的规范序位（对外导出，供审计/文档/测试引用同一份数字）。 */
export const MODIFIER_ORDER = {
  /** 生成式（`ops.sweep`）：取代输入几何，恒在链首（`OP_STAGE_ORDER.generate`）。 */
  sweep: 5,
  relief: 10,
  warp: 20,
  ripple: 30,
  subdiv: 34,
  bevel: 36,
  cut: 38,
  deform: 40,
  conform: 42,
  displace: 44,
  solidify: 46,
  plates: 48,
  mirror: 50,
  normals: 52,
} as const;

/**
 * 历史参数袋 `ops` 的一次性解析（按袋对象缓存）：各 `ops.*` modifier 的 legacy 适配器共用同一份
 * `readOps` 结果（校验一次，8 个适配器不重复解析）。键缺失返回 undefined，不触碰 readOps。
 */
const opsBagCache = new WeakMap<object, RowOpsDecl | undefined>();
function opsOfBag(bag: Readonly<Record<string, unknown>>): RowOpsDecl | undefined {
  if (bag["ops"] === undefined || bag["ops"] === null) return undefined;
  if (opsBagCache.has(bag)) return opsBagCache.get(bag);
  const parsed = readOps({ ops: bag["ops"] });
  opsBagCache.set(bag, parsed);
  return parsed;
}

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
      after: ["conform"],
      before: ["solidify", "plates", "mirror", "normals"],
      note: "高度场位移（历史 `displace` 预设采样器）或 `ops.displace`（ripple / noise{freq,octaves,seed}，复用 fbm3 内核）",
      legacy: {
        keys: ["displace", "ops"],
        extract: (bag) => {
          const opDecl = opsOfBag(bag)?.displace;
          if (opDecl) return opDecl as unknown as Record<string, unknown>;
          const options = bag["displace"] as DisplacePresetOptions | undefined;
          return options && options.amplitude > 0 ? { options } : undefined;
        },
      },
    },
    (geometry, params) => {
      const options = record(params)["options"] as DisplacePresetOptions | undefined;
      if (options) {
        if (!(options.amplitude > 0)) return geometry;
        const sampler = samplerFor(options.source, options.params);
        return applyDisplace(geometry, sampler, options);
      }
      // `ops.displace` 分支（params 即 DisplaceOpDecl：{ ripple?, noise? }）。
      return applyDisplaceOp(geometry, params as DisplaceOpDecl);
    },
  )
  .define(
    {
      op: "solidify",
      stage: "shape",
      order: MODIFIER_ORDER.solidify,
      after: ["displace"],
      before: ["plates", "mirror", "normals"],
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
      after: ["solidify"],
      before: ["mirror", "normals"],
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
      after: ["relief", "warp", "ripple"],
      before: ["bevel", "cut", "deform", "conform", "displace", "solidify", "plates", "mirror", "normals"],
      note: "Catmull-Clark 细分（历史 `ops.subdiv`）",
      legacy: {
        keys: ["ops"],
        extract: (bag) => {
          const subdiv = opsOfBag(bag)?.subdiv;
          if (!subdiv) return undefined;
          return {
            levels: subdiv.levels,
            ...(subdiv.boundary === undefined ? {} : { boundary: subdiv.boundary }),
            ...(subdiv.cage === undefined ? {} : { cage: subdiv.cage }),
            ...(subdiv.crease === undefined ? {} : { crease: subdiv.crease }),
          };
        },
      },
    },
    (geometry, params) => {
      const levels = record(params)["levels"] as number | undefined;
      const boundary = record(params)["boundary"] as SubdivBoundary | undefined;
      const cage = record(params)["cage"] as SubdivCage | undefined;
      const crease = record(params)["crease"] as { angle?: number; edges?: number[] } | undefined;
      if (levels === undefined) return geometry;
      return subdivideGeometry(geometry, {
        levels,
        ...(boundary === undefined ? {} : { boundary }),
        ...(cage === undefined ? {} : { cage }),
        ...(crease === undefined ? {} : { crease }),
      });
    },
  )
  .define(
    {
      op: "mirror",
      stage: "emit",
      order: MODIFIER_ORDER.mirror,
      after: ["plates", "subdiv"],
      before: ["normals"],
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
  )
  // ─── `ops` 算子栈（B0-1 / B1-1..5）：全部以独立 modifier 落地，params 即已解析的 op 声明 ───
  .define(
    {
      op: "sweep",
      stage: "shape",
      order: MODIFIER_ORDER.sweep,
      before: ["subdiv", "bevel", "cut", "deform", "conform", "displace", "solidify", "plates", "mirror", "normals"],
      note: "生成式扫掠（历史 `ops.sweep`）：取代输入几何，恒在链首",
      legacy: {
        keys: ["ops"],
        extract: (bag) => opsOfBag(bag)?.sweep as unknown as Record<string, unknown> | undefined,
      },
    },
    (geometry, params) => applySweepOp(geometry, params as unknown as SweepOpDecl),
  )
  .define(
    {
      op: "bevel",
      stage: "shape",
      order: MODIFIER_ORDER.bevel,
      after: ["subdiv"],
      before: ["cut", "deform", "conform", "displace", "solidify", "plates", "mirror", "normals"],
      note: "角度限定倒角（`ops.bevel`，B1-1）",
      legacy: {
        keys: ["ops"],
        extract: (bag) => opsOfBag(bag)?.bevel as unknown as Record<string, unknown> | undefined,
      },
    },
    (geometry, params) => applyBevel(geometry, params as unknown as BevelOpDecl),
  )
  .define(
    {
      op: "cut",
      stage: "shape",
      order: MODIFIER_ORDER.cut,
      after: ["bevel"],
      before: ["deform", "conform", "displace", "solidify", "plates", "mirror", "normals"],
      note: "平面切 + 封口（`ops.cut`，B1-2）",
      legacy: {
        keys: ["ops"],
        extract: (bag) => opsOfBag(bag)?.cut as unknown as Record<string, unknown> | undefined,
      },
    },
    (geometry, params) => {
      const cut = params as unknown as CutOpDecl;
      return applyCut(geometry, { plane: cut.plane, keep: cut.keep, cap: cut.cap });
    },
  )
  .define(
    {
      op: "deform",
      stage: "shape",
      order: MODIFIER_ORDER.deform,
      after: ["cut"],
      before: ["conform", "displace", "solidify", "plates", "mirror", "normals"],
      note: "弯折 / 扭转（`ops.deform`，B1-3）",
      legacy: {
        keys: ["ops"],
        extract: (bag) => opsOfBag(bag)?.deform as unknown as Record<string, unknown> | undefined,
      },
    },
    (geometry, params) => applyDeform(geometry, params as unknown as DeformOpDecl),
  )
  .define(
    {
      op: "conform",
      stage: "shape",
      order: MODIFIER_ORDER.conform,
      after: ["deform"],
      before: ["displace", "solidify", "plates", "mirror", "normals"],
      note: "贴合目标面（`ops.conform`，B1-4）",
      legacy: {
        keys: ["ops"],
        extract: (bag) => opsOfBag(bag)?.conform as unknown as Record<string, unknown> | undefined,
      },
    },
    (geometry, params) => {
      const conform = params as unknown as ConformOpDecl;
      return applyConform(geometry, { target: conform.target, offset: conform.offset, mode: conform.mode });
    },
  )
  .define(
    {
      op: "normals",
      stage: "emit",
      order: MODIFIER_ORDER.normals,
      after: ["mirror", "plates", "solidify", "displace", "subdiv", "conform", "deform", "cut", "bevel"],
      note: "Auto Smooth + Weighted Normal（`ops.normals`，B0-3）",
      legacy: {
        keys: ["ops"],
        extract: (bag) => opsOfBag(bag)?.normals as unknown as Record<string, unknown> | undefined,
      },
    },
    (geometry, params) => {
      const normals = params as unknown as NormalsOpDecl;
      return applyNormals(geometry, {
        autoSmooth: normals.autoSmooth,
        weighted: normals.weighted,
        ...(normals.mode === undefined ? {} : { mode: normals.mode }),
        ...(normals.weight === undefined ? {} : { weight: normals.weight }),
        ...(normals.threshold === undefined ? {} : { threshold: normals.threshold }),
        ...(normals.keepSharp === undefined ? {} : { keepSharp: normals.keepSharp }),
      });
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

const EXPLICIT_MODIFIER_KEYS: ReadonlySet<string> = new Set(["id", "op", "params", "enabled", "selection"]);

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
        throw new SceneBakeError("modifier/param-invalid", `${at}: 不认识的键 "${key}"（可用 id / op / params / enabled / selection）`, { key });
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
    // 选择谓词（B1-2）：结构在读取期按 scene-framework 纯数据校验；当前烘焙侧几何算子均未声明
    // supportsSelection —— 写了 selection 一律显式报错（不静默忽略变成全选）。
    if (item["selection"] !== undefined) {
      if (geometryModifiers.schemaOf(op).supportsSelection !== true) {
        throw new SceneBakeError(
          "modifier/selection-unsupported",
          `${at}: 修改器 "${op}" 不支持 selection 选择谓词（烘焙侧几何算子暂未声明 supportsSelection）`,
          { op },
        );
      }
      try {
        parseModifierSelection(item["selection"], `${at}.selection`);
      } catch (error) {
        throw new SceneBakeError(
          "modifier/selection-invalid",
          error instanceof Error ? error.message : String(error),
          { value: item["selection"] },
        );
      }
    }
    const decl: ModifierDecl = {
      op,
      ...(item["id"] === undefined ? {} : { id: item["id"] as string }),
      ...(item["enabled"] === undefined ? {} : { enabled: item["enabled"] as boolean }),
      ...(item["params"] === undefined ? {} : { params: item["params"] as Record<string, unknown> }),
      ...(item["selection"] === undefined
        ? {}
        : { selection: parseModifierSelection(item["selection"], `${at}.selection`) }),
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
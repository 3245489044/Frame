/**
 * Shader 变体治理（对标 Unity `IPreprocessShaders` / `ShaderVariantCollection`）：
 * 变体 = 「材质着色特征 × 渲染上下文」的确定性描述符。构建期据此产出预热清单，
 * 运行时未登记组合走异步编译兜底并记入 `runtimeVariants`——白名单只作预热，**永不阻断**。
 *
 * 职责边界：
 * - `describeShaderVariant` / `shaderVariantKeyOf`：纯函数，只读材质属性，不碰 WebGL；
 * - `ShaderVariantTracker`：运行时账本（已知集合来自清单、未知集合进 runtimeVariants）；
 * - `shaderVariantUsage` / `recordShaderVariantUse`：材质构建旁路用量记录（给构建期扫描做对照）。
 *
 * 不依赖 DOM / WebGL，可在 Node 单测直接覆盖。
 */

import * as THREE from "three";
import { renderPolicyOf } from "./materialBuilder.js";

/** 渲染上下文轴：变体是否已在此前编译过与这些开关相关（改档位 / 开关会切到新 key）。 */
export interface ShaderVariantContext {
  /** 画质档位序号（`qualityRank`）；缺省 -1 表示「未指定档位」（构建期并集扫描仍由调用方显式给）。 */
  readonly qualityRank?: number;
  /** 阴影贴图是否参与渲染。 */
  readonly shadows?: boolean;
  /** 后处理管线是否参与渲染（false = 直出 / bypass）。 */
  readonly post?: boolean;
}

export interface NormalizedShaderVariantContext {
  readonly qualityRank: number;
  readonly shadows: boolean;
  readonly post: boolean;
}

export interface ShaderVariantParts {
  readonly materialType: string;
  readonly opticalClass: string;
  readonly defines?: Readonly<Record<string, unknown>>;
  readonly features?: readonly string[];
  readonly side?: number;
  readonly customProgramCacheKey?: string;
  readonly context?: ShaderVariantContext;
}

export interface ShaderVariantDescriptor {
  /** 确定性、可读的变体键（无哈希）：同输入必得同 key。 */
  readonly key: string;
  readonly materialType: string;
  readonly opticalClass: string;
  readonly defines: Readonly<Record<string, string>>;
  readonly features: readonly string[];
  readonly context: NormalizedShaderVariantContext;
}

export type ShaderVariantTrigger = "compile" | "render";

/** 运行时未登记变体记录（进 `PerfReport.draw.runtimeVariants`，下次构建收录）。 */
export interface RuntimeVariantRecord {
  readonly key: string;
  readonly materialType: string;
  readonly opticalClass: string;
  readonly context: NormalizedShaderVariantContext;
  /** 首次发现次数累计（同一 key 再次出现只累加）。 */
  readonly count: number;
  /** 首次发现时刻（epoch ms）。 */
  readonly firstSeenAt: number;
  readonly lastTrigger: ShaderVariantTrigger;
  readonly triggers: { readonly compile: number; readonly render: number };
  /** 是否已通过异步编译回填（`markCompiled`）。 */
  readonly compiled: boolean;
  /** 异步编译耗时（ms）；未编译为 null。 */
  readonly compileMs: number | null;
}

export interface VariantObservation {
  readonly known: boolean;
  readonly descriptor: ShaderVariantDescriptor;
  readonly record: RuntimeVariantRecord | null;
}

const TEXTURE_SLOTS = [
  "map",
  "normalMap",
  "roughnessMap",
  "metalnessMap",
  "aoMap",
  "emissiveMap",
  "alphaMap",
  "bumpMap",
  "displacementMap",
  "lightMap",
] as const;

type AnyMaterial = THREE.Material & {
  defines?: Record<string, unknown>;
  alphaTest?: number;
  vertexColors?: boolean;
  flatShading?: boolean;
  [key: string]: unknown;
};

function normalizeContext(context: ShaderVariantContext | undefined): NormalizedShaderVariantContext {
  return Object.freeze({
    qualityRank: typeof context?.qualityRank === "number" && Number.isFinite(context.qualityRank) ? context.qualityRank : -1,
    shadows: context?.shadows !== false,
    post: context?.post !== false,
  });
}

function normalizeDefines(defines: Readonly<Record<string, unknown>> | undefined): Readonly<Record<string, string>> {
  if (!defines) return Object.freeze({});
  const out: Record<string, string> = {};
  for (const key of Object.keys(defines).sort()) {
    const value = defines[key];
    if (value === undefined || value === null) continue;
    out[key] = String(value);
  }
  return Object.freeze(out);
}

function normalizeFeatures(features: readonly string[] | undefined): readonly string[] {
  if (!features || features.length === 0) return Object.freeze([]);
  return Object.freeze([...new Set(features)].sort());
}

/**
 * 变体键唯一生成处：运行时描述符与构建期预热清单必须共用这一份，否则白名单永远对不上。
 *
 * 形态：`sv1|<MaterialType>|<opticalClass>|q<rank>|sh:<0|1>|post:<0|1>|def:<k=v,...>|feat:<a,b>|side:<n>|ck:<customKey>`
 */
export function shaderVariantKeyOf(parts: ShaderVariantParts): string {
  const context = normalizeContext(parts.context);
  const defines = normalizeDefines(parts.defines);
  const features = normalizeFeatures(parts.features);
  const defText = Object.keys(defines)
    .map((key) => `${key}=${defines[key]}`)
    .join(",");
  return [
    "sv1",
    parts.materialType || "Material",
    parts.opticalClass || "opaque",
    `q${context.qualityRank}`,
    `sh:${context.shadows ? 1 : 0}`,
    `post:${context.post ? 1 : 0}`,
    `def:${defText}`,
    `feat:${features.join(",")}`,
    `side:${typeof parts.side === "number" ? parts.side : 0}`,
    `ck:${parts.customProgramCacheKey ?? ""}`,
  ].join("|");
}

function materialFeatures(material: AnyMaterial): string[] {
  const features: string[] = [];
  for (const slot of TEXTURE_SLOTS) {
    if (material[slot]) features.push(slot);
  }
  if ((material.alphaTest ?? 0) > 0) features.push("alphaTest");
  if (material.transparent === true) features.push("transparent");
  if (material.vertexColors === true) features.push("vertexColors");
  if (material.flatShading === true) features.push("flatShading");
  const proto = THREE.Material.prototype as unknown as AnyMaterial;
  if (material.onBeforeCompile !== proto.onBeforeCompile) features.push("onBeforeCompile");
  return features;
}

function customProgramKeyOf(material: AnyMaterial): string | undefined {
  const proto = THREE.Material.prototype as unknown as AnyMaterial;
  const custom = material.customProgramCacheKey;
  if (typeof custom !== "function" || custom === proto.customProgramCacheKey) return undefined;
  try {
    return String(custom.call(material));
  } catch {
    return "-";
  }
}

/** 从真实 THREE 材质导出变体描述符（只读属性，不触发任何编译）。 */
export function describeShaderVariant(
  material: THREE.Material,
  context?: ShaderVariantContext,
): ShaderVariantDescriptor {
  const any = material as AnyMaterial;
  const ctx = normalizeContext(context);
  const opticalClass = renderPolicyOf(material).opticalClass;
  const materialType = material.type || "Material";
  const defines = normalizeDefines(any.defines);
  const features = normalizeFeatures(materialFeatures(any));
  const customProgramCacheKey = customProgramKeyOf(any);
  const key = shaderVariantKeyOf({
    materialType,
    opticalClass,
    defines,
    features,
    side: material.side,
    customProgramCacheKey,
    context: ctx,
  });
  return Object.freeze({
    key,
    materialType,
    opticalClass,
    defines,
    features,
    context: ctx,
  });
}

interface MutableRecord {
  key: string;
  materialType: string;
  opticalClass: string;
  context: NormalizedShaderVariantContext;
  count: number;
  firstSeenAt: number;
  lastTrigger: ShaderVariantTrigger;
  compile: number;
  render: number;
  compiled: boolean;
  compileMs: number | null;
}

function freezeRecord(record: MutableRecord): RuntimeVariantRecord {
  return Object.freeze({
    key: record.key,
    materialType: record.materialType,
    opticalClass: record.opticalClass,
    context: record.context,
    count: record.count,
    firstSeenAt: record.firstSeenAt,
    lastTrigger: record.lastTrigger,
    triggers: Object.freeze({ compile: record.compile, render: record.render }),
    compiled: record.compiled,
    compileMs: record.compileMs,
  });
}

function isDescriptor(target: THREE.Material | ShaderVariantDescriptor): target is ShaderVariantDescriptor {
  return (target as ShaderVariantDescriptor).key !== undefined && (target as THREE.Material).isMaterial !== true;
}

/**
 * 运行时变体账本：`manifestKeys` 是构建期预热清单（只作已知集合），
 * 任何未登记组合都允许出现——记入 `runtimeVariants`，由下次构建收录。
 */
export class ShaderVariantTracker {
  private readonly known = new Set<string>();
  private readonly records = new Map<string, MutableRecord>();
  private readonly descriptorCache = new WeakMap<THREE.Material, { ctxKey: string; descriptor: ShaderVariantDescriptor }>();
  private context: ShaderVariantContext;

  constructor(options: { manifestKeys?: Iterable<string>; context?: ShaderVariantContext } = {}) {
    if (options.manifestKeys) {
      for (const key of options.manifestKeys) {
        if (typeof key === "string" && key.length > 0) this.known.add(key);
      }
    }
    this.context = { ...(options.context ?? {}) };
  }

  /** 更新当前渲染上下文（换档 / 开关阴影 / 切后处理时调用）。 */
  setContext(context: ShaderVariantContext): void {
    this.context = { ...context };
  }

  getContext(): ShaderVariantContext {
    return { ...this.context };
  }

  isKnown(key: string): boolean {
    return this.known.has(key);
  }

  /** 登记一个已知变体（例如清单异步加载完成时补充）。 */
  learn(key: string): void {
    if (key) this.known.add(key);
  }

  /** 描述符缓存：提交钩子每帧调用的热路径，同材质同上下文不重复拼 key。 */
  private describeCached(material: THREE.Material, context: ShaderVariantContext | undefined): ShaderVariantDescriptor {
    const resolved = context ?? this.context;
    const ctx = normalizeContext(resolved);
    const ctxKey = `${ctx.qualityRank}|${ctx.shadows ? 1 : 0}|${ctx.post ? 1 : 0}`;
    const cached = this.descriptorCache.get(material);
    if (cached && cached.ctxKey === ctxKey) return cached.descriptor;
    const descriptor = describeShaderVariant(material, resolved);
    this.descriptorCache.set(material, { ctxKey, descriptor });
    return descriptor;
  }

  /** 观察一个材质 / 描述符：已知集合内直接返回；未登记则进入 runtimeVariants 并累加计数。 */
  observe(
    target: THREE.Material | ShaderVariantDescriptor,
    trigger: ShaderVariantTrigger,
    context?: ShaderVariantContext,
  ): VariantObservation {
    const descriptor = isDescriptor(target) ? target : this.describeCached(target, context);
    if (this.known.has(descriptor.key)) {
      return { known: true, descriptor, record: null };
    }
    let record = this.records.get(descriptor.key);
    if (!record) {
      record = {
        key: descriptor.key,
        materialType: descriptor.materialType,
        opticalClass: descriptor.opticalClass,
        context: descriptor.context,
        count: 0,
        firstSeenAt: Date.now(),
        lastTrigger: trigger,
        compile: 0,
        render: 0,
        compiled: false,
        compileMs: null,
      };
      this.records.set(descriptor.key, record);
    }
    record.count += 1;
    record.lastTrigger = trigger;
    if (trigger === "compile") record.compile += 1;
    else record.render += 1;
    return { known: false, descriptor, record: freezeRecord(record) };
  }

  /** 异步编译完成后回填（单条或一批 key）。 */
  markCompiled(keys: string | readonly string[], compileMs: number): void {
    const list = typeof keys === "string" ? [keys] : keys;
    const ms = Number.isFinite(compileMs) ? Math.max(0, Math.round(compileMs * 100) / 100) : 0;
    for (const key of list) {
      const record = this.records.get(key);
      if (!record) continue;
      record.compiled = true;
      record.compileMs = ms;
    }
  }

  /** 尚未回填编译结果的未登记变体 key。 */
  pendingKeys(): string[] {
    const out: string[] = [];
    for (const record of this.records.values()) {
      if (!record.compiled) out.push(record.key);
    }
    return out;
  }

  get runtimeCount(): number {
    return this.records.size;
  }

  /** 运行时未登记变体快照（按首次发现顺序）。 */
  snapshot(): RuntimeVariantRecord[] {
    return [...this.records.values()].map(freezeRecord);
  }
}

/** 材质构建旁路用量账目（`materialBuilder` / `materialCanon` 调 `recordShaderVariantUse`）。 */
class ShaderVariantUsageLog {
  private readonly seen = new WeakSet<THREE.Material>();
  private readonly entries = new Map<string, { descriptor: ShaderVariantDescriptor; count: number }>();

  record(material: THREE.Material, context?: ShaderVariantContext): void {
    if (this.seen.has(material)) return;
    this.seen.add(material);
    try {
      const descriptor = describeShaderVariant(material, context);
      const existing = this.entries.get(descriptor.key);
      if (existing) existing.count += 1;
      else this.entries.set(descriptor.key, { descriptor, count: 1 });
    } catch {
      // 旁路记录失败绝不影响材质构建
    }
  }

  snapshot(): { descriptor: ShaderVariantDescriptor; count: number }[] {
    return [...this.entries.values()].map((entry) => ({ descriptor: entry.descriptor, count: entry.count }));
  }

  clear(): void {
    this.entries.clear();
  }
}

export const shaderVariantUsage = new ShaderVariantUsageLog();

/** 材质构建 / 归一化旁路记录用到的 define 组合（每个材质实例只记一次）。 */
export function recordShaderVariantUse(material: THREE.Material, context?: ShaderVariantContext): void {
  shaderVariantUsage.record(material, context);
}
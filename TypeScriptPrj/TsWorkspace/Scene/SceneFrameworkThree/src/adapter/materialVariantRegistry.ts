/**
 * 材质变体注册表（基础通用框架 · 表现侧 G1 配套）。
 *
 * 问题背景：同一源材质需要多种着色变体（贴花裁剪 / 场损伤切槽 / 表面特效…）时，业务侧各自
 * `cloneMaterialWithEnhancers` 会按网格 / 按片重复克隆，造成三件事：
 *   1. 实例数随网格（或碎片片数）线性膨胀（拆除 clip 材质 1557 份）；
 *   2. 首次使用时同时创建大量新 program，把 three 的 `onFirstUse → getProgramInfoLog`
 *      同步链接阻塞叠加到同一帧（拆除命中帧 30 个 program ≈ 24 s 卡死）；
 *   3. 没有统一的「变体清单」可供预热器（`RenderSystem.prepareMaterials`）枚举。
 *
 * 本模块只提供一个与玩法无关的注册表原语：
 * - 键 = `(source 材质实例, featureKey)`，同键永远返回同一 handle / 同一 material（幂等）；
 * - `acquire()/release()` 只做引用计数；**不**在计数归零时 dispose（program 留在 renderer 缓存，
 *   回合重置可复用），生命周期归 `registry.dispose()`；
 * - `handles()` 给出全部变体清单，供预热执行器在装载期一次性异步预热；
 * - 创建返回 null = 该源材质不可克隆（如自定义 ShaderMaterial），handle 回落为源材质本身并计
 *   `unsupported`，调用方照常可挂接但不要期待裁剪/变体效果。
 *
 * 纪律：变体一旦创建，不得在运行期改 `material.needsUpdate` / 重装增强器（会导致重新编译）；
 * 业务侧不得绕过本注册表直接克隆变体材质。
 */

import type * as THREE from "three";

/** 变体创建结果：共享材质 + 释放函数（释放函数由 `registry.dispose()` 统一调用）。 */
export interface MaterialVariantCreation {
  readonly material: THREE.Material;
  dispose(): void;
}

/** 变体声明：源材质 × 特征键 → 共享变体材质。 */
export interface MaterialVariantSpec {
  /** 源材质（身份键；WeakMap 持有，源材质释放即回收）。 */
  readonly source: THREE.Material;
  /** 进入 program cache key 的代码特征键（不得包含逐实例可变值）。 */
  readonly featureKey: string;
  /** 克隆 + 安装增强器；返回 null 表示该源材质不可克隆（回落源材质）。 */
  readonly create: (source: THREE.Material) => MaterialVariantCreation | null;
}

/** 变体句柄：同一 (source, featureKey) 全局唯一。 */
export interface MaterialVariantHandle {
  /** 注册表内唯一键（`mv:<seq>:<featureKey>`）。 */
  readonly key: string;
  readonly source: THREE.Material;
  readonly featureKey: string;
  /** 共享变体材质（不可克隆时为 source 本身）。 */
  readonly material: THREE.Material;
  /** 是否真的创建了变体材质（false = 源材质不可克隆，已回落）。 */
  readonly supported: boolean;
  /** 当前挂接引用数（acquire/release 记账，仅诊断用）。 */
  readonly refs: number;
  /** 挂接一次：refs++ 并返回共享材质。 */
  acquire(): THREE.Material;
  /** 解除一次挂接：refs--（不低于 0）。 */
  release(): void;
}

/** 注册表统计（诊断 / 门禁读数）。 */
export interface MaterialVariantRegistryStats {
  /** 已登记变体总数（含不可克隆回落）。 */
  readonly variants: number;
  /** 实际创建了变体材质的数量。 */
  readonly supported: number;
  /** 不可克隆回落数量。 */
  readonly unsupported: number;
  /** 当前全部句柄的挂接引用总数。 */
  readonly attachments: number;
}

interface MutableVariantRecord {
  readonly key: string;
  readonly source: THREE.Material;
  readonly featureKey: string;
  readonly material: THREE.Material;
  readonly supported: boolean;
  readonly dispose: (() => void) | null;
  readonly refs: { count: number };
  readonly handle: MaterialVariantHandle;
}

export class MaterialVariantRegistry {
  private bySource = new WeakMap<THREE.Material, Map<string, MutableVariantRecord>>();
  private readonly records = new Map<string, MutableVariantRecord>();
  private nextSeq = 1;
  private disposed = false;

  /**
   * 获取（或创建）变体句柄：同 `(spec.source, spec.featureKey)` 幂等返回同一 handle。
   * 已 dispose 的注册表再次调用会抛出（防止释放后静默重建从未预热的新材质）。
   */
  variant(spec: MaterialVariantSpec): MaterialVariantHandle {
    if (this.disposed) throw new Error('材质变体注册表已释放');
    let bucket = this.bySource.get(spec.source);
    if (bucket === undefined) {
      bucket = new Map<string, MutableVariantRecord>();
      this.bySource.set(spec.source, bucket);
    }
    const existing = bucket.get(spec.featureKey);
    if (existing !== undefined) return existing.handle;

    let created: MaterialVariantCreation | null = null;
    try {
      created = spec.create(spec.source);
    } catch {
      created = null;
    }
    const key = `mv:${this.nextSeq}:${spec.featureKey}`;
    this.nextSeq += 1;
    const material = created !== null ? created.material : spec.source;
    const refs = { count: 0 };
    const handle: MaterialVariantHandle = {
      key,
      source: spec.source,
      featureKey: spec.featureKey,
      material,
      supported: created !== null,
      get refs(): number {
        return refs.count;
      },
      acquire: (): THREE.Material => {
        refs.count += 1;
        return material;
      },
      release: (): void => {
        if (refs.count > 0) refs.count -= 1;
      },
    };
    const record: MutableVariantRecord = {
      key,
      source: spec.source,
      featureKey: spec.featureKey,
      material,
      supported: created !== null,
      dispose: created !== null ? () => created.dispose() : null,
      refs,
      handle,
    };
    bucket.set(spec.featureKey, record);
    this.records.set(key, record);
    return handle;
  }

  /** 全部已登记变体句柄（按登记顺序；供预热执行器枚举）。 */
  handles(): readonly MaterialVariantHandle[] {
    const out: MaterialVariantHandle[] = [];
    for (const record of this.records.values()) out.push(record.handle);
    return out;
  }

  /** 诊断统计。 */
  stats(): MaterialVariantRegistryStats {
    let supported = 0;
    let attachments = 0;
    for (const record of this.records.values()) {
      if (record.supported) supported += 1;
      attachments += record.refs.count;
    }
    return {
      variants: this.records.size,
      supported,
      unsupported: this.records.size - supported,
      attachments,
    };
  }

  /** 释放全部变体材质（只在整场景 / 整会话销毁时调用；回合重置不得调用）。 */
  dispose(): void {
    if (this.disposed) return;
    this.disposed = true;
    for (const record of this.records.values()) {
      try {
        record.dispose?.();
      } catch {
        // 单个变体释放失败不影响其余变体释放
      }
    }
    this.records.clear();
    this.bySource = new WeakMap<THREE.Material, Map<string, MutableVariantRecord>>();
  }
}
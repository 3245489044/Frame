/**
 * 几何构建契约（引擎无关侧）。
 *
 * 纯声明与注册协议：不创建 BufferGeometry，不依赖 THREE / DOM。
 * Three 适配器（geometry-kit / SceneFrameworkThree）按 BuiltGeometry 的描述
 * 落到具体 BufferGeometry；离线烘焙与运行时装配共用同一份 builder 注册。
 *
 * 一个 builder 对应一种原语/复合造型（box / cylinder / sphere / torus /
 * cone / sweep / lathe / ellipsoid ...），产品侧可通过 GeometryRegistry 追加。
 */

import type { Aabb } from "../math/aabb.js";
import type { Diagnostic } from "../diagnostics.js";

/** 构建参数：builder 自定义键值；全部可 JSON 往返，不允许函数/类实例。 */
export type BuilderParams = Record<string, unknown>;

/** 构建结果的引擎无关描述。适配器据此生成具体几何。 */
export interface BuiltGeometry {
  /** 对应 builder kind。 */
  kind: string;
  /** 参数快照（已通过校验、归一化后的副本）。 */
  params: BuilderParams;
  /** 包围盒（局部坐标，center 原点）。 */
  bounds: Aabb;
  /** 预估三角数（绘制量预算用）。 */
  triangles: number;
  /** 可选：脊线/剖面等结构化描述，供适配器解释 sweep/lathe。 */
  outline?: unknown;
}

/** 几何 builder：校验参数 + 产出引擎无关描述。 */
export interface GeometryBuilder {
  /** 注册名，如 "crate" / "cylinder" / "torus"。 */
  readonly kind: string;
  /** 参数校验；返回诊断数组，空数组表示通过。 */
  validate(params: BuilderParams): Diagnostic[];
  /** 产出几何描述；validate 通过后再调用。 */
  build(params: BuilderParams): BuiltGeometry;
}

/** 几何 builder 注册表：内置原语与产品扩展在此统一登记。 */
export class GeometryRegistry {
  private readonly builders = new Map<string, GeometryBuilder>();

  register(builder: GeometryBuilder): void {
    if (this.builders.has(builder.kind)) {
      throw new Error(`GeometryRegistry: kind "${builder.kind}" 已注册`);
    }
    this.builders.set(builder.kind, builder);
  }

  /** 覆盖已注册条目（用于测试替换或产品层覆写内置默认）。 */
  override(builder: GeometryBuilder): void {
    this.builders.set(builder.kind, builder);
  }

  get(kind: string): GeometryBuilder | undefined {
    return this.builders.get(kind);
  }

  has(kind: string): boolean {
    return this.builders.has(kind);
  }

  list(): readonly string[] {
    return [...this.builders.keys()].sort();
  }

  /** 校验 + 构建一步完成；builder 缺失返回 undefined。 */
  resolve(kind: string, params: BuilderParams): { geometry: BuiltGeometry; diagnostics: Diagnostic[] } | undefined {
    const builder = this.builders.get(kind);
    if (!builder) return undefined;
    const diagnostics = builder.validate(params);
    return { geometry: builder.build(params), diagnostics };
  }
}

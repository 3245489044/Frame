/**
 * 高度采样器类型注册表 —— 引擎无关纯计算协议。
 *
 * 配方 JSON 不能携带函数（不可序列化、不可跨机复现），因此高度场采样只写一条
 * 描述符：`type` 命名运行期注册过的采样器，`params` 是可 JSON 往返的参数表。
 * 适配器在烘焙/运行时按类型名从注册表取出工厂，用参数表构造采样器，再喂给
 * `computeDisplacement`。新增采样器 = 向注册表登记一个工厂，不改配方形态。
 */

import type { HeightSampler } from "./displace.js";

/** 采样器描述符：只携带类型名与参数，不内联函数；可 JSON 往返。 */
export interface SamplerDescriptor {
  /** 注册表内的采样器类型名。 */
  readonly type: string;
  /** 采样器参数（键值均可序列化）。 */
  readonly params?: Record<string, unknown>;
}

/** 采样器工厂：由参数表构造一个高度采样器。 */
export type SamplerFactory = (params: Record<string, unknown>) => HeightSampler;

/** 采样器层错误：稳定 code，供上层门禁/诊断归类。 */
export class SamplerError extends Error {
  readonly code: string;
  readonly detail: unknown;
  constructor(code: string, message: string, detail?: unknown) {
    super(message);
    this.code = code;
    this.detail = detail;
  }
}

/** 采样器注册表：内置与产品扩展的采样器工厂在此统一登记。 */
export class SamplerRegistry {
  private readonly factories = new Map<string, SamplerFactory>();

  register(type: string, factory: SamplerFactory): void {
    if (this.factories.has(type)) {
      throw new SamplerError("sampler/duplicate-type", `采样器类型 "${type}" 已注册`, { type });
    }
    this.factories.set(type, factory);
  }

  /** 覆盖已注册条目（测试替换或产品层覆写内置默认）。 */
  override(type: string, factory: SamplerFactory): void {
    this.factories.set(type, factory);
  }

  get(type: string): SamplerFactory | undefined {
    return this.factories.get(type);
  }

  has(type: string): boolean {
    return this.factories.has(type);
  }

  list(): readonly string[] {
    return [...this.factories.keys()].sort();
  }

  /** 按描述符解析采样器；类型未注册返回 undefined（不静默兜底成 0）。 */
  resolve(descriptor: SamplerDescriptor): HeightSampler | undefined {
    const factory = this.factories.get(descriptor.type);
    if (!factory) return undefined;
    return factory(descriptor.params ?? {});
  }

  /** 同 `resolve`，但类型缺失时抛 `sampler/unknown-type`，供必须命中采样器的链路使用。 */
  require(descriptor: SamplerDescriptor): HeightSampler {
    const sampler = this.resolve(descriptor);
    if (!sampler) {
      throw new SamplerError("sampler/unknown-type", `未注册的采样器类型: ${descriptor.type}`, {
        type: descriptor.type,
      });
    }
    return sampler;
  }
}

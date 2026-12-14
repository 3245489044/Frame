/**
 * 编排上下文黑板：阶段间产物按注册过的 key 存取，阶段不直接互引领域对象。
 *
 * - 产物值只读回写；临时阶段状态（占用表、组状态等）走 `scratch()`，不进产物契约；
 * - 诊断通道与随机作用域由上下文统一持有，阶段经句柄取用；
 * - `snapshot()` 提供浅拷贝快照，供重试回滚与阶段隔离核对。
 *
 * 内核不持有任何领域类型；key 表 K 由接入域声明。
 */

import type { DiagnosticPort, RandomPort } from "./ports.js";

/** 上下文产物表约束：key 为字符串，值为任意只读产物。 */
export type ContextMap = Record<string, unknown>;

export interface GenerationContext<K extends ContextMap = ContextMap> {
  /** 读产物；未产出返回 undefined。 */
  get<TKey extends keyof K>(key: TKey): Readonly<K[TKey]> | undefined;
  /** 回写产物。 */
  set<TKey extends keyof K>(key: TKey, value: Readonly<K[TKey]>): void;
  /** 域侧私有临时状态袋：不进摘要、不跨阶段契约共享。 */
  scratch(): Map<string, unknown>;
  /** 诊断通道句柄。 */
  diagnostics(): DiagnosticPort;
  /** 随机作用域句柄；阶段不需要随机时可为 undefined。 */
  random(): RandomPort | undefined;
  /** 浅拷贝快照：产物袋与临时袋各自复制一层。 */
  snapshot(): GenerationContext<K>;
}

export class ContextImpl<K extends ContextMap = ContextMap> implements GenerationContext<K> {
  private readonly values = new Map<keyof K, Readonly<unknown>>();
  private readonly scratchMap = new Map<string, unknown>();

  constructor(
    private readonly diag: DiagnosticPort,
    private readonly rnd: RandomPort | undefined,
  ) {}

  get<TKey extends keyof K>(key: TKey): Readonly<K[TKey]> | undefined {
    const value = this.values.get(key);
    return value === undefined ? undefined : (value as Readonly<K[TKey]>);
  }

  set<TKey extends keyof K>(key: TKey, value: Readonly<K[TKey]>): void {
    this.values.set(key, value);
  }

  scratch(): Map<string, unknown> {
    return this.scratchMap;
  }

  diagnostics(): DiagnosticPort {
    return this.diag;
  }

  random(): RandomPort | undefined {
    return this.rnd;
  }

  snapshot(): GenerationContext<K> {
    const copy = new ContextImpl<K>(this.diag, this.rnd);
    for (const [key, value] of this.values) copy.values.set(key, value);
    for (const [key, value] of this.scratchMap) copy.scratchMap.set(key, value);
    return copy;
  }
}

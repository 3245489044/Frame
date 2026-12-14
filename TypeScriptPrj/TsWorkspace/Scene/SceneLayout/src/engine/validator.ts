/**
 * 不变量校验执行器：有序执行接入域提供的规则谓词。
 *
 * 内核只负责按注册顺序逐条调用、共享诊断通道；每条规则判定什么、发什么码，
 * 由接入域实现。连通分量等中性图遍历原语可作为独立工具另挂，不在本层绑定领域关系。
 */

import type { ContextMap, GenerationContext } from "./context.js";
import type { DiagnosticPort } from "./ports.js";

export interface Rule<K extends ContextMap = ContextMap> {
  readonly id: string;
  /** 对当前上下文做不变量判定，结论写入诊断通道。 */
  check(ctx: GenerationContext<K>, diag: DiagnosticPort): void;
}

export class ValidatorRunner<K extends ContextMap = ContextMap> {
  private readonly rules: Rule<K>[] = [];

  add(rule: Rule<K>): this {
    this.rules.push(rule);
    return this;
  }

  /** 按注册顺序执行全部规则。 */
  run(ctx: GenerationContext<K>, diag: DiagnosticPort): void {
    for (const rule of this.rules) rule.check(ctx, diag);
  }

  get size(): number {
    return this.rules.length;
  }
}

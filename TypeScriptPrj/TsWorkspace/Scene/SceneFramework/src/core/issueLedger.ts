/**
 * Drain 问题台账（引擎无关纯协议）。
 *
 * 收敛装配层 / 目录层各自写一份「追加消息 + 取走即清空」数组的重复样板：
 * - `record` 追加一条事实问题；
 * - `drain` 取走当前全部记录并清空，不跨世代累积；
 * - `reset` 主动清空（兜底路径用）。
 *
 * 纪律：台账只记事实，不兜底、不借件；消息文本由产品层组装，框架不解释语义。
 */
export class IssueLedger<T = string> {
  private readonly items: T[] = [];

  /** 记一条问题。 */
  record(item: T): void {
    this.items.push(item);
  }

  /** 当前条数（诊断 / 单测断言用）。 */
  get size(): number {
    return this.items.length;
  }

  /** 取走全部记录并清空（drain 口径）；返回快照数组，与入参无引用共享。 */
  drain(): readonly T[] {
    const drained = this.items.slice();
    this.items.length = 0;
    return drained;
  }

  /** 主动清空（不取走内容）。 */
  reset(): void {
    this.items.length = 0;
  }
}

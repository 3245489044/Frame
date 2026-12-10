/**
 * 单生产者的事件队列：系统之间传"已经发生的事"，不传状态。
 *
 * 为什么内核里要有这个东西：ECS 的硬约束是"系统之间只通过世界状态和事件通信"。
 * 出弹、扑咬、死亡、拾取、伤害这些都是一次性事实，塞进组件会变成"需要谁去清掉它"
 * 的第二套生命周期；而各处手写 `array.push` + `array.splice(0)` 又各自漏了：
 * 要么没上限（爆帧时无界增长），要么清空时机不一致（有人在遍历里清、有人下一帧清）。
 *
 * 语义刻意做窄：
 * - `push` 满容量返回 false 并计数，**不抛错**——掉事件比掉帧好，但要能观测到；
 * - `drain` 按 FIFO 交付并清空，遍历期间不允许再 `drain`（防止重入把队列清两次）；
 * - `collect` 给需要"拿到数组再自己处理"的调用方，避免每帧 `splice`。
 */

export class EventQueue<T> {
  private items: T[] = [];
  /** 读游标：`drain` 只推进指针，不在循环里 `shift()`（那是 O(n) 挪动）。 */
  private head = 0;
  private droppedCount = 0;
  private draining = false;

  constructor(private readonly limit = 1024) {
    if (!Number.isInteger(limit) || limit <= 0) {
      throw new Error(`EventQueue 容量必须是正整数，收到 ${limit}`);
    }
  }

  push(event: T): boolean {
    if (this.items.length - this.head >= this.limit) {
      this.droppedCount++;
      return false;
    }
    this.items.push(event);
    return true;
  }

  peek(): T | undefined {
    return this.items[this.head];
  }

  /** FIFO 交付并清空；返回交付条数。回调里再 `push` 的新事件留到下一次 `drain`。 */
  drain(visit: (event: T) => void): number {
    if (this.draining) throw new Error('EventQueue 不允许重入 drain');
    this.draining = true;
    try {
      // 先钉住本批的边界：交付过程中 push 进来的事件不能在同一批里被消费
      // （否则"收到事件 → 再产生事件"会在这个循环里无限续命）。
      const end = this.items.length;
      let count = 0;
      while (this.head < end) {
        const event = this.items[this.head++];
        count++;
        visit(event);
      }
      this.compact(end);
      return count;
    } finally {
      this.draining = false;
    }
  }

  /** 追加到调用方数组并清空（`out` 由调用方复用/清空）。 */
  collect(out: T[]): number {
    if (this.draining) throw new Error('EventQueue 不允许在 drain 中 collect');
    const end = this.items.length;
    let count = 0;
    while (this.head < end) {
      out.push(this.items[this.head++]);
      count++;
    }
    this.compact(end);
    return count;
  }

  clear(): void {
    this.items = [];
    this.head = 0;
  }

  get size(): number {
    return this.items.length - this.head;
  }

  get capacity(): number {
    return this.limit;
  }

  /** 因容量上限被丢弃的事件数（累计，`clear` 不清零）。 */
  get dropped(): number {
    return this.droppedCount;
  }

  /** 丢掉已交付的前缀；`end` 之后（交付过程中新推入的）原样留在队里。 */
  private compact(end: number): void {
    if (end >= this.items.length) {
      this.items = [];
      this.head = 0;
      return;
    }
    this.items = this.items.slice(end);
    this.head = 0;
  }
}

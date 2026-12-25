/**
 * 决策上下文聚拢点：显式作用域内的 `DecisionLedger`（与 `withObservedStreams` 同款同步栈）。
 *
 * 用途：一次生成（一局 / 一栋 / 一批）只需在外层 `withDecisionLedger(ledger, () => …)`，
 * 其内任意站点经 `decide` / 决策适配器产生的 `DecisionRecord` 自动汇入同一个账本——
 * 调用链不再逐层透传账本参数（聚拢点唯一）。
 *
 * 硬口径：
 * - 同步作用域，`try / finally` 保证异常路径弹出，不跨异步任务 / 不跨种子泄漏；
 * - 无作用域时 `recordToCurrentLedger` 为无操作（零开销）；
 * - 嵌套作用域取最内层账本（子作用域可单独采集）。
 */

import type { DecisionLedger } from "./ledger.js";
import type { PlacementRecord } from "../layout/types.js";
import type { DecisionRecord } from "./types.js";

const stack: DecisionLedger[] = [];

/** 当前活动作用域的决策账本（无作用域返回 undefined）。 */
export function currentDecisionLedger(): DecisionLedger | undefined {
  return stack[stack.length - 1];
}

/** 在指定决策账本作用域内执行 `fn`；退出（含异常）即出栈。 */
export function withDecisionLedger<T>(ledger: DecisionLedger, fn: () => T): T {
  stack.push(ledger);
  try {
    return fn();
  } finally {
    stack.pop();
  }
}

/** 把一次决策记录汇入当前作用域账本（无作用域 = 无操作）。 */
export function recordToCurrentLedger(record: DecisionRecord): void {
  stack[stack.length - 1]?.record(record);
}

/** 把一次落位记录（`place.*`）汇入当前作用域账本（无作用域 = 无操作）。 */
export function recordPlacementToCurrentLedger(record: PlacementRecord): void {
  stack[stack.length - 1]?.recordPlacement(record);
}

/** 当前活动作用域深度（测试 / 诊断用：正常退出后应为 0）。 */
export function activeDecisionLedgerDepth(): number {
  return stack.length;
}
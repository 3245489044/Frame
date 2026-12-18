/**
 * 作用域钩子守卫（通用）：`attach` 返回卸载函数，`run` 期间生效，结束（含异常路径）自动卸载。
 *
 * 用于日志 / 账本监听 / 临时订阅等一次性挂载场景，避免手写 try/finally 漏摘。
 */

export function withScopedHook<TResult>(
  attach: () => (() => void) | void,
  run: () => TResult,
): TResult {
  const detach = attach();
  try {
    return run();
  } finally {
    if (typeof detach === 'function') detach();
  }
}
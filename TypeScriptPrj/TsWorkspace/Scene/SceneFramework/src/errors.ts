/**
 * 框架领域错误基类 —— 引擎无关纯类型。
 *
 * 此前每个模块各自复制一份同构的 `{ code, detail } extends Error` 构造器；
 * 这里收敛成单一基类，各模块错误类只保留类名与 code 前缀，公开行为不变。
 *
 * 纪律：`detail` 保持可 JSON 往返的 `unknown`；不依赖 THREE/DOM，可在 Node 单测直接断言。
 */

/** 框架领域错误的公共接口：稳定 code 供门禁/诊断归类，detail 携带上下文。 */
export interface FrameworkErrorLike {
  readonly code: string;
  readonly detail?: unknown;
}

/** 框架领域错误基类。子类不传构造器即可复用 `(code, message, detail?)` 签名。 */
export class FrameworkError extends Error implements FrameworkErrorLike {
  readonly code: string;
  readonly detail?: unknown;

  constructor(code: string, message: string, detail?: unknown) {
    super(message);
    this.code = code;
    this.detail = detail;
    // 保留具体子类名，便于 `error.name` 与调试栈识别。
    this.name = new.target.name;
  }
}

/** 类型守卫：判断未知异常是否为本框架领域错误。 */
export function isFrameworkError(error: unknown): error is FrameworkError {
  return error instanceof FrameworkError;
}

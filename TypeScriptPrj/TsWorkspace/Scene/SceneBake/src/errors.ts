/** 带稳定错误码的异常：所有对外失败都必须是可机读的 code，禁止裸 throw 字符串。 */
export class SceneBakeError extends Error {
  readonly code: string;
  readonly detail?: unknown;

  constructor(code: string, message: string, detail?: unknown) {
    super(message);
    this.name = "SceneBakeError";
    this.code = code;
    if (detail !== undefined) this.detail = detail;
  }
}

export function isSceneBakeError(value: unknown): value is SceneBakeError {
  return value instanceof SceneBakeError;
}

/** 统一把未知异常收敛成 {code,message}，供信封输出。 */
export function toFailure(value: unknown): { code: string; message: string } {
  if (isSceneBakeError(value)) return { code: value.code, message: value.message };
  if (value instanceof Error) return { code: "internal/unhandled", message: value.message };
  return { code: "internal/unhandled", message: String(value) };
}

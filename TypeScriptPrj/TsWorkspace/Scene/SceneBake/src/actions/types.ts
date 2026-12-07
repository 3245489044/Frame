/** 动作结果信封：所有 CLI action 的唯一返回形态。 */

export interface ActionIssue {
  code: string;
  message: string;
  detail?: unknown;
}

export interface ActionResult {
  status: "success" | "failure";
  message: string;
  data: Record<string, unknown>;
  errors: ActionIssue[];
  warnings: ActionIssue[];
}

export function success(message: string, data: Record<string, unknown>, warnings: ActionIssue[] = []): ActionResult {
  return { status: "success", message, data, errors: [], warnings };
}

export function failure(message: string, errors: ActionIssue[], data: Record<string, unknown> = {}): ActionResult {
  return { status: "failure", message, data, errors, warnings: [] };
}

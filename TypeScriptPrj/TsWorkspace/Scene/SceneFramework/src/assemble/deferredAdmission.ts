/**
 * 两阶段延迟准入（通用）：依赖「最终存活集合」才能裁决的条目先暂存，主流程结束后回放。
 *
 * 典型场景：挂墙饰件要等全部结构件落定、确认宿主墙最终存活后才能判宿主 / 槽位 / 边界。
 * 内核只负责顺序回放与 accept / reject 分流；具体裁决条件与副作用由调用方以端口注入。
 */

export type DeferredVerdict<TReason extends string> =
  | { readonly ok: true }
  | { readonly ok: false; readonly reason: TReason };

export interface DeferredAdmissionPorts<TEntry, TContext, TReason extends string> {
  /** 单条裁决：通过返回 `{ ok: true }`；拒绝返回原因键。 */
  readonly resolve: (entry: TEntry, context: TContext) => DeferredVerdict<TReason>;
  readonly onAccepted: (entry: TEntry, context: TContext) => void;
  readonly onRejected: (entry: TEntry, reason: TReason, context: TContext) => void;
}

export interface DeferredAdmissionTally {
  readonly accepted: number;
  readonly rejected: number;
}

/**
 * 按原顺序回放延迟条目：逐条裁决，分流到 onAccepted / onRejected，并返回计数。
 * 纯编排：不读随机、不碰几何、不持有状态。
 */
export function runDeferredAdmission<TEntry, TContext, TReason extends string>(
  pending: readonly TEntry[],
  context: TContext,
  ports: DeferredAdmissionPorts<TEntry, TContext, TReason>,
): DeferredAdmissionTally {
  let accepted = 0;
  let rejected = 0;
  for (const entry of pending) {
    const verdict = ports.resolve(entry, context);
    if (verdict.ok) {
      ports.onAccepted(entry, context);
      accepted += 1;
    } else {
      ports.onRejected(entry, verdict.reason, context);
      rejected += 1;
    }
  }
  return { accepted, rejected };
}
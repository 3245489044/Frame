/**
 * RenderPost 的稳定错误码。
 *
 * 纪律（见 00-并发实施总览 §2.6）：缺输入、句柄未写、引用计数越界等一律抛稳定 code，
 * 不静默当 0 或钳制后放行 —— 上层据此定位接线错误，而不是等画面发黑。
 */
export class RenderPostError extends Error {
  constructor(
    readonly code: string,
    detail?: string,
  ) {
    super(detail ? `[${code}] ${detail}` : `[${code}]`);
    this.name = 'RenderPostError';
  }
}

/** 缺失必需输入纹理；detail 为句柄名。 */
export const E_INPUT_MISSING = 'render-post/input-missing';
/** 句柄名未在登记表内。 */
export const E_UNKNOWN_HANDLE = 'render-post/unknown-handle';
/** 目标池未分配调用方请求的目标（FrameGraph 未申请）。 */
export const E_TARGET_MISSING = 'render-post/target-missing';
/** 释放未 acquire 过的共享资源，或引用计数已归零仍释放。 */
export const E_SHARED_UNKNOWN = 'render-post/shared-unknown';
export const E_SHARED_OVER_RELEASE = 'render-post/shared-over-release';

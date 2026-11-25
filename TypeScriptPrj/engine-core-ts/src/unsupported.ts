/**
 * 尚未移植的 API：显式失败，禁止静默降级（对应设计文档 INV-5）。
 */
export class UnsupportedApiError extends Error {
  constructor(api: string) {
    super(`TS 内核尚未实现：${api}（权威实现为 C# GameEditor.Core）`);
    this.name = 'UnsupportedApiError';
  }
}

export const visibleChunks = (..._args: unknown[]): never => {
  throw new UnsupportedApiError('visibleChunks');
};

export const sample = (..._args: unknown[]): never => {
  throw new UnsupportedApiError('sample');
};

export const sampleMacro = (..._args: unknown[]): never => {
  throw new UnsupportedApiError('sampleMacro');
};

export const blockRules = (..._args: unknown[]): never => {
  throw new UnsupportedApiError('blockRules');
};

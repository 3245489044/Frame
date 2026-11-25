// INV-5：未移植 API 必须显式抛错，禁止静默降级。
import test from 'node:test';
import assert from 'node:assert/strict';

import * as core from '../dist/index.js';

// visibleChunks 已由 visibility.ts 实现，移出未移植清单。
const unsupportedApis = ['sample', 'sampleMacro', 'blockRules'];

for (const api of unsupportedApis) {
  test(`unsupported: ${api} 必须显式抛 UnsupportedApiError`, () => {
    assert.throws(
      () => core[api](),
      (error) => error instanceof core.UnsupportedApiError && error.name === 'UnsupportedApiError',
    );
  });
}

// 把 C# 契约生成物同步进 TS 包（真源在 Projects/Plug/Engine/contract/generated）。
// 漂移由 test/contract.test.mjs 逐字节对比兜底。
import { copyFileSync, existsSync, mkdirSync } from 'node:fs';
import { dirname, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';

const here = dirname(fileURLToPath(import.meta.url));
const repoRoot = resolve(here, '../../../..');
const source = resolve(repoRoot, 'Projects/Plug/Engine/contract/generated/engine-core.contract.ts');
const target = resolve(here, '../src/contract.generated.ts');

if (!existsSync(source)) {
  console.error(`[sync-contract] 缺失契约生成物：${source}`);
  console.error('[sync-contract] 请先在 Engine 目录执行 ContractTests --emit-contract');
  process.exit(1);
}

mkdirSync(dirname(target), { recursive: true });
copyFileSync(source, target);
console.log(`[sync-contract] ${source} -> ${target}`);

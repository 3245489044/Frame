// 把 C# 契约生成物同步进 TS 包（真源在 Projects/Plug/Engine/contract/generated）。
// 漂移由 test/contract.test.mjs 逐字节对比兜底。
import { copyFileSync, existsSync, mkdirSync } from 'node:fs';
import { dirname, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';

const here = dirname(fileURLToPath(import.meta.url));
const repoRoot = resolve(here, '../../../..');
const sourceDir = resolve(repoRoot, 'Projects/Plug/Engine/contract/generated');

const files = ['engine-core.contract.ts', 'blocks.generated.ts', 'gameplay.generated.ts'];

for (const file of files) {
  const source = resolve(sourceDir, file);
  if (!existsSync(source)) {
    console.error(`[sync-contract] 缺失契约生成物：${source}`);
    console.error('[sync-contract] 请先在 Engine 目录执行 ContractTests --emit-contract <dir> --voxel <voxel.generated.json>');
    process.exit(1);
  }
}

mkdirSync(resolve(here, '../src'), { recursive: true });
for (const file of files) {
  const source = resolve(sourceDir, file);
  const target = resolve(here, '../src', file === 'engine-core.contract.ts' ? 'contract.generated.ts' : file);
  copyFileSync(source, target);
  console.log(`[sync-contract] ${source} -> ${target}`);
}

// 契约一致性：TS 包内的生成物必须与 Engine 的 C# 生成物逐字节一致。
import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { dirname, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';

import * as contract from '../dist/contract.generated.js';

const here = dirname(fileURLToPath(import.meta.url));
const generated = resolve(here, '../src/contract.generated.ts');
const source = resolve(here, '../../../../Projects/Plug/Engine/contract/generated/engine-core.contract.ts');

test('contract.generated.ts 与 C# 输出逐字节一致', () => {
  assert.equal(readFileSync(generated, 'utf8'), readFileSync(source, 'utf8'));
});

test('契约常量可被 TS 消费', () => {
  assert.equal(contract.CONTRACT_SCHEMA_VERSION, 1);
  assert.equal(contract.WORLD_UNITS.UnitsPerMeter, 100);
  assert.equal(contract.WORLD_UNITS.EditQuantumMeters, 0.01);
  assert.equal(contract.ChangeKind.Dirty, 0);
  assert.equal(contract.ChangeKind.FullResync, 2);
  assert.equal(contract.SlicePlane.XZ, 1);
  assert.deepEqual([...contract.MICRO_AXES], ['m', 'b', 'f', 'v', 'e0', 'e1', 'e2']);
  assert.deepEqual([...contract.MATERIAL_NAMES], ['air', 'stone', 'dirt', 'grass', 'sand', 'water']);
});

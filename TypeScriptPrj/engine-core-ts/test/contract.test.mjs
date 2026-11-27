// 契约一致性：TS 包内的生成物必须与 Engine 的 C# 生成物逐字节一致。
import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { dirname, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';

import * as contract from '../dist/contract.generated.js';
import * as blocks from '../dist/blocks.generated.js';
import * as gameplay from '../dist/gameplay.generated.js';

const here = dirname(fileURLToPath(import.meta.url));
const sourceDir = resolve(here, '../../../../Projects/Plug/Engine/contract/generated');

test('contract.generated.ts 与 C# 输出逐字节一致', () => {
  assert.equal(
    readFileSync(resolve(here, '../src/contract.generated.ts'), 'utf8'),
    readFileSync(resolve(sourceDir, 'engine-core.contract.ts'), 'utf8'),
  );
});

test('blocks.generated.ts 与 C# 输出逐字节一致', () => {
  assert.equal(
    readFileSync(resolve(here, '../src/blocks.generated.ts'), 'utf8'),
    readFileSync(resolve(sourceDir, 'blocks.generated.ts'), 'utf8'),
  );
});

test('gameplay.generated.ts 与 C# 输出逐字节一致', () => {
  assert.equal(
    readFileSync(resolve(here, '../src/gameplay.generated.ts'), 'utf8'),
    readFileSync(resolve(sourceDir, 'gameplay.generated.ts'), 'utf8'),
  );
});

test('碎片参数表：36 项且关键值与旧常量一致', () => {
  assert.equal(gameplay.FRAGMENT_PARAM_COUNT, 36);
  assert.equal(gameplay.FRAGMENT_PARAMS.length, 36);
  assert.equal(gameplay.FRAGMENT_PARAMS[0], 980);
  assert.equal(gameplay.FRAGMENT_PARAMS[3], 1 / 3);
  assert.deepEqual([...gameplay.FRAGMENT_PARAMS.slice(10, 13)], [0.55, 0.3, 0.15]);
  assert.deepEqual([...gameplay.FRAGMENT_PARAMS.slice(31, 36)], [1, 0.14, 1, 1, 1200]);
});

test('方块物理轴：每块 6 项且全部有限', () => {
  for (const block of blocks.BLOCKS) {
    assert.equal(block.physics.length, 6, `方块 '${block.name}' 物理轴数`);
    for (const value of block.physics) {
      assert.ok(Number.isFinite(value), `方块 '${block.name}' 物理轴含非有限值`);
    }
  }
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

test('方块视觉表：键集合闭合且无重复', () => {
  assert.equal(blocks.BLOCKS.length, blocks.BLOCK_COUNT);
  const ids = blocks.BLOCKS.map((block) => block.id);
  assert.deepEqual(ids, [...ids].sort((a, b) => a - b), 'ID 必须升序');
  assert.equal(new Set(ids).size, ids.length, 'ID 不得重复');
  assert.deepEqual(ids, Array.from({ length: ids.length }, (_, i) => i), 'ID 必须从 0 连续');

  const names = blocks.BLOCKS.map((block) => block.name);
  assert.equal(new Set(names).size, names.length, '名称不得重复');

  for (const block of blocks.BLOCKS) {
    for (const channel of block.albedo) {
      assert.ok(channel >= 0 && channel <= 1, `${block.name} albedo 越界：${channel}`);
    }
    assert.ok(block.lightEmission >= 0 && block.lightEmission <= 15, `${block.name} 发光越界`);
    assert.ok(
      ['air', 'opaque', 'cutout', 'translucent', 'liquid'].includes(block.renderClass),
      `${block.name} 渲染类别非法：${block.renderClass}`,
    );
  }

  assert.equal(blocks.BLOCKS[0].name, 'air');
  assert.equal(blocks.BLOCKS.find((block) => block.name === 'lava')?.lightEmission, 15);
});

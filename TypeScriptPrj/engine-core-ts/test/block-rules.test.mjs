// T1 方块规则表：声明解析严格校验；缺字段/重复 ID/越界/悬空掉落引用一律显式抛错。
import test from 'node:test';
import assert from 'node:assert/strict';

import { BlockRuleTable } from '../dist/block-rules.js';

function block(overrides = {}) {
  return {
    Id: 1,
    Name: 'stone',
    DisplayName: '石头',
    Hardness: 1.5,
    Solid: true,
    Liquid: false,
    Replaceable: false,
    LightEmission: 0,
    Tool: 'Pickaxe',
    ToolTier: 1,
    Drops: [{ NodeId: 1, Count: 1 }],
    ...overrides,
  };
}

function declaration(blocks) {
  return { Blocks: blocks };
}

const AIR = block({
  Id: 0,
  Name: 'air',
  DisplayName: '空气',
  Hardness: 0,
  Solid: false,
  Replaceable: true,
  Tool: 'None',
  ToolTier: 0,
  Drops: [],
});

test('block-rules: 合法声明装配并可查询', () => {
  const table = BlockRuleTable.fromDeclaration(declaration([AIR, block()]));

  assert.equal(table.size, 2);
  assert.equal(table.has(0), true);
  assert.equal(table.has(1), true);
  assert.equal(table.has(9), false);

  const stone = table.get(1);
  assert.deepEqual(stone, {
    id: 1,
    name: 'stone',
    displayName: '石头',
    hardness: 1.5,
    solid: true,
    liquid: false,
    replaceable: false,
    lightEmission: 0,
    tool: 'Pickaxe',
    toolTier: 1,
    drops: [{ nodeId: 1, count: 1 }],
  });
  assert.equal(table.get(0).tool, 'None');
});

test('block-rules: 工具类别大小写不敏感并归一为规范名', () => {
  const table = BlockRuleTable.fromDeclaration(declaration([AIR, block({ Tool: 'pickaxe' })]));
  assert.equal(table.get(1).tool, 'Pickaxe');
});

test('block-rules: 未知 ID 查询显式抛错', () => {
  const table = BlockRuleTable.fromDeclaration(declaration([AIR]));
  assert.throws(() => table.get(42), /BlockRuleTable: 缺少方块 ID 42/);
  assert.throws(() => table.get(0.5), /BlockRuleTable: 缺少方块 ID 0.5/);
});

test('block-rules: 重复 ID 抛错', () => {
  assert.throws(
    () => BlockRuleTable.fromDeclaration(declaration([AIR, block({ Name: 'stone-a' }), block({ Name: 'stone-b' })])),
    /方块 ID 1 重复/,
  );
});

test('block-rules: 字段缺失或类型错误抛错', () => {
  const missingDisplayName = block();
  delete missingDisplayName.DisplayName;
  assert.throws(
    () => BlockRuleTable.fromDeclaration(declaration([AIR, missingDisplayName])),
    /Blocks\[1\] 缺少字段 'DisplayName'/,
  );

  const missingDrops = block();
  delete missingDrops.Drops;
  assert.throws(
    () => BlockRuleTable.fromDeclaration(declaration([AIR, missingDrops])),
    /Blocks\[1\] 缺少字段 'Drops'/,
  );

  assert.throws(
    () => BlockRuleTable.fromDeclaration(declaration([AIR, block({ Solid: 1 })])),
    /字段 'Solid' 必须是布尔值/,
  );

  assert.throws(
    () => BlockRuleTable.fromDeclaration(declaration([AIR, block({ Id: 1.5 })])),
    /字段 'Id' 必须是整数/,
  );
});

test('block-rules: 数值越界抛错', () => {
  assert.throws(
    () => BlockRuleTable.fromDeclaration(declaration([AIR, block({ LightEmission: 16 })])),
    /字段 'LightEmission' 越界/,
  );
  assert.throws(
    () => BlockRuleTable.fromDeclaration(declaration([AIR, block({ Hardness: -1 })])),
    /字段 'Hardness' 不能为负/,
  );
  assert.throws(
    () => BlockRuleTable.fromDeclaration(declaration([AIR, block({ ToolTier: 4 })])),
    /字段 'ToolTier' 越界/,
  );
  assert.throws(
    () => BlockRuleTable.fromDeclaration(declaration([AIR, block({ Id: 70000 })])),
    /字段 'Id' 越界/,
  );
  assert.throws(
    () => BlockRuleTable.fromDeclaration(declaration([AIR, block({ Drops: [{ NodeId: 1, Count: 0 }] })])),
    /字段 'Count' 越界/,
  );
  assert.throws(
    () => BlockRuleTable.fromDeclaration(declaration([AIR, block({ Tool: 'Hammer' })])),
    /字段 'Tool' 取值非法/,
  );
});

test('block-rules: 掉落引用未知节点抛错', () => {
  assert.throws(
    () => BlockRuleTable.fromDeclaration(declaration([AIR, block({ Drops: [{ NodeId: 7, Count: 1 }] })])),
    /掉落引用未知节点 7/,
  );
});

test('block-rules: 根结构或行结构非法抛错', () => {
  assert.throws(() => BlockRuleTable.fromDeclaration(null), /声明根必须是对象/);
  assert.throws(() => BlockRuleTable.fromDeclaration([]), /声明根必须是对象/);
  assert.throws(() => BlockRuleTable.fromDeclaration({}), /声明根 缺少字段 'Blocks'/);
  assert.throws(() => BlockRuleTable.fromDeclaration({ Blocks: {} }), /字段 'Blocks' 必须是数组/);
  assert.throws(() => BlockRuleTable.fromDeclaration({ Blocks: [null] }), /Blocks\[0\] 必须是对象/);
  assert.throws(
    () => BlockRuleTable.fromDeclaration({ Blocks: [block({ Drops: [null] })] }),
    /Blocks\[0\]\.Drops\[0\] 必须是对象/,
  );
});

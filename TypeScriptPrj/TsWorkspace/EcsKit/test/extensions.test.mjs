/**
 * 扩展设施测试：空间索引、资源桶、世界指纹、单例查询。
 * 这些是"通用能力"，不涉及任何游戏语义，所以断言只按几何/哈希/键值语义写。
 */

import { strict as assert } from 'node:assert';
import test from 'node:test';

import {
  NULL_ENTITY,
  SpatialHash,
  World,
  defineNumeric,
  defineObject,
  defineTag,
  fingerprint,
} from '../build/index.js';

test('SpatialHash：半径查询包含边界、按距离再按 key 排序', () => {
  const grid = new SpatialHash(4);
  grid.insert(1, 0, 0);
  grid.insert(2, 3, 4); // 恰好 5m：边界应包含
  grid.insert(3, 10, 0); // 超出半径
  grid.insert(4, -1.5, 0.5);

  const hits = grid.collectCircle(0, 0, 5);
  assert.deepEqual(hits.map((hit) => hit.key), [1, 4, 2]);
  assert.equal(hits[2].distance, 5);
  assert.equal(grid.size, 4);
});

test('SpatialHash：移动换格后查询跟随、remove/has/get 一致', () => {
  const grid = new SpatialHash(2);
  grid.insert(7, 0.5, 0.5);
  assert.equal(grid.has(7), true);
  assert.deepEqual(grid.get(7), { x: 0.5, z: 0.5 });

  // 同 key 重复 insert = 移动，不应留下旧格子的影子
  grid.insert(7, 40, 40);
  assert.equal(grid.collectCircle(0, 0, 2).length, 0);
  assert.equal(grid.collectCircle(40, 40, 1).length, 1);
  assert.equal(grid.size, 1);

  assert.equal(grid.remove(7), true);
  assert.equal(grid.remove(7), false);
  assert.equal(grid.size, 0);
  assert.equal(grid.nearest(0, 0, 100), null);
});

test('SpatialHash：nearest 等距取小 key，空网格返回 null', () => {
  const grid = new SpatialHash(8);
  grid.insert(9, 2, 0);
  grid.insert(3, -2, 0);
  const hit = grid.nearest(0, 0, 10);
  assert.equal(hit.key, 3);
  assert.equal(hit.distance, 2);
  assert.equal(grid.nearest(0, 0, 1), null);
  grid.clear();
  assert.equal(grid.size, 0);
});

test('SpatialHash：非有限坐标与非正 cellSize 直接报错', () => {
  assert.throws(() => new SpatialHash(0), /cellSize/);
  const grid = new SpatialHash(1);
  assert.throws(() => grid.insert(1, Number.NaN, 0), /非有限坐标/);
});

test('ResourceStore：类型化键值、require 缺失报错、set 返回值', () => {
  const world = new World();
  const clock = world.resources.set('clock', { now: 0, tick: 0 });
  assert.equal(clock, world.resources.require('clock'));
  clock.now = 1.5;
  assert.equal(world.resources.require('clock').now, 1.5);
  assert.equal(world.resources.has('missing'), false);
  assert.throws(() => world.resources.require('missing'), /缺少资源/);
  world.resources.delete('clock');
  assert.equal(world.resources.has('clock'), false);
});

const Pos = defineObject('ext.Pos', () => ({ x: 0, y: 0, z: 0 }));
const Label = defineObject('ext.Label', () => ({ text: '' }));
const Speed = defineNumeric('ext.Speed', { vx: 'f32', vz: 'f32' });
const Marker = defineTag('ext.Marker');
const Empty = defineTag('ext.Empty');

test('firstEntity/first：返回首个匹配，不分配整份名单', () => {
  const world = new World();
  const a = world.spawn(Pos, Label, { type: Speed, value: { vx: 1 } }, Marker);
  assert.equal(world.query(Pos, Speed).firstEntity(), a);
  const first = world.query(Pos, Label).first();
  assert.equal(first.entity, a);
  assert.equal(first.b.text, '');
  assert.equal(world.num(a, Speed, 'vx'), 1);
  assert.equal(world.query(Empty).firstEntity(), NULL_ENTITY);
  assert.equal(world.query(Pos, Empty).first(), null);
});

test('fingerprint：同操作序列相等，数值列一改立刻不同，对象列不参与', () => {
  const build = (bump) => {
    const world = new World();
    for (let i = 0; i < 5; i++) {
      world.spawn(Pos, Marker, {
        type: Speed,
        value: { vx: i, vz: bump && i === 3 ? 1 : 0 },
      });
    }
    return world;
  };

  const a = build(false);
  const b = build(false);
  const c = build(true);

  const fields = [{ type: Speed, field: 'vx' }, { type: Speed, field: 'vz' }];
  assert.equal(fingerprint(a, fields), fingerprint(b, fields));
  assert.notEqual(fingerprint(a, fields), fingerprint(c, fields));

  // 只改对象组件的可见字段：指纹不变（对象列由业务侧自己投影）
  const first = a.query(Pos).first();
  first.a.x = 999;
  assert.equal(fingerprint(a, fields), fingerprint(b, fields));
});

test('fingerprint：对象组件按路径参与哈希', () => {
  const world = new World();
  world.spawn(Pos, Label);
  const fields = [{ type: Pos, path: 'x' }];
  const before = fingerprint(world, [], fields);
  world.query(Pos).first().a.x = 1;
  assert.notEqual(before, fingerprint(world, [], fields));
  // 路径缺失按 NaN 混入，不会静默变成 0
  assert.notEqual(
    fingerprint(world, [], [{ type: Pos, path: 'missing.value' }]),
    fingerprint(world, [], [{ type: Pos, path: 'x' }]),
  );
});

test('fingerprint：销毁后重建同数据，版本位变化使指纹不同', () => {
  const world = new World();
  const fields = [{ type: Speed, field: 'vx' }];
  const a = world.spawn(Pos, { type: Speed, value: { vx: 1 } });
  const before = fingerprint(world, fields);
  world.destroy(a);
  const b = world.spawn(Pos, { type: Speed, value: { vx: 1 } });
  assert.notEqual(a, b); // 同一槽位、版本 +1
  assert.notEqual(before, fingerprint(world, fields));
});

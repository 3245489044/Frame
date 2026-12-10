/**
 * 实体台账测试：`EntityTable`（业务键 ↔ 句柄）与 `EntityQueue`（出生顺序 + 上限淘汰）。
 *
 * 两者共用一条纪律：**实体销毁时台账必须自动摘干净**。这里的断言就压这一条，
 * 外加"台账不拥有实体"（清表不销毁）与"dispose 后解绑"两个边界。
 */

import { strict as assert } from 'node:assert';
import test from 'node:test';

import { EntityQueue, EntityTable, World, defineNumeric } from '../build/index.js';

const Tag = defineNumeric('registry.Tag', { n: 'i32' });

test('EntityTable：登记、按业务键取回、反查键', () => {
  const world = new World();
  const table = new EntityTable(world);
  const a = world.spawn(Tag);
  const b = world.spawn(Tag);

  table.set(7, a);
  table.set('residue:3', b);
  assert.equal(table.size, 2);
  assert.equal(table.get(7), a);
  assert.equal(table.get('residue:3'), b);
  assert.equal(table.get(99), undefined);
  assert.equal(table.has(7), true);
  assert.equal(table.keyOf(a), 7, '反查键必须拿得回业务键');
  table.dispose();
});

test('EntityTable：实体销毁后自动摘除（正反两向都不留悬挂）', () => {
  const world = new World();
  const table = new EntityTable(world);
  const a = world.spawn(Tag);
  const b = world.spawn(Tag);
  table.set(1, a);
  table.set(2, b);

  world.destroy(a);
  assert.equal(table.size, 1);
  assert.equal(table.has(1), false, '键侧要摘掉');
  assert.equal(table.keyOf(a), undefined, '反查侧也要摘掉');
  assert.equal(table.get(2), b, '没被销毁的那项不受影响');

  world.clear();
  assert.equal(table.size, 0, 'clear 会逐个销毁，钩子把表清空');
  table.dispose();
});

test('EntityTable：同键覆盖 / 同实体换键都不留旧的悬挂项', () => {
  const world = new World();
  const table = new EntityTable(world);
  const a = world.spawn(Tag);
  const b = world.spawn(Tag);

  table.set(1, a);
  table.set(1, b);
  assert.equal(table.get(1), b);
  assert.equal(table.keyOf(a), undefined, '旧实体的反查项要清掉');
  assert.equal(table.size, 1);

  table.set(2, b);
  assert.equal(table.has(1), false, '同实体换键时旧键要清掉');
  assert.equal(table.get(2), b);
  assert.equal(table.size, 1);
  table.dispose();
});

test('EntityTable：delete/clear 只动台账，不销毁实体', () => {
  const world = new World();
  const table = new EntityTable(world);
  const a = world.spawn(Tag);
  table.set(1, a);

  assert.equal(table.delete(1), true);
  assert.equal(table.delete(1), false, '再删一次是 false');
  assert.equal(world.isAlive(a), true, '台账没有销毁实体的权力');

  table.set(2, a);
  table.clear();
  assert.equal(table.size, 0);
  assert.equal(world.isAlive(a), true);
  table.dispose();
});

test('EntityTable：dispose 之后不再跟随世界', () => {
  const world = new World();
  const table = new EntityTable(world);
  const a = world.spawn(Tag);
  table.set(1, a);
  table.dispose();

  assert.equal(table.size, 0, 'dispose 顺带清表');
  const b = world.spawn(Tag);
  table.set(2, b);
  world.destroy(b);
  assert.equal(table.size, 1, '钩子已解绑，销毁不再摘除（表成了普通 Map）');
  table.dispose();
});

test('EntityQueue：FIFO 顺序与只读视图', () => {
  const world = new World();
  const queue = new EntityQueue(world);
  const a = world.spawn(Tag);
  const b = world.spawn(Tag);
  queue.push(a);
  queue.push(b);

  assert.equal(queue.size, 2);
  assert.equal(queue.peek(), a);
  assert.deepEqual([...queue.values()], [a, b], 'values() 的顺序就是出生顺序');
  assert.equal(queue.shift(), a);
  assert.equal(queue.shift(), b);
  assert.equal(queue.peek(), undefined);
  queue.dispose();
});

test('EntityQueue：外部销毁自动出队，evictOldest 按出生顺序丢最旧', () => {
  const world = new World();
  const queue = new EntityQueue(world);
  const all = [];
  for (let i = 0; i < 5; i++) {
    const entity = world.spawn(Tag);
    all.push(entity);
    queue.push(entity);
  }

  world.destroy(all[2]);
  assert.equal(queue.size, 4, '被外部销毁的那项自动出队');
  assert.deepEqual([...queue.values()], [all[0], all[1], all[3], all[4]]);

  const evicted = queue.evictOldest(2);
  assert.equal(evicted, 2, '超出的两片被销毁');
  assert.deepEqual([...queue.values()], [all[3], all[4]], '留下的是最新的两个');
  assert.equal(world.isAlive(all[0]), false);
  assert.equal(world.isAlive(all[1]), false);

  // 幂等：再收一次不该多销毁
  assert.equal(queue.evictOldest(2), 0);
  queue.dispose();
});

test('EntityQueue：clear 只清队列，不销毁实体；dispose 后解绑', () => {
  const world = new World();
  const queue = new EntityQueue(world);
  const a = world.spawn(Tag);
  queue.push(a);
  queue.clear();
  assert.equal(queue.size, 0);
  assert.equal(world.isAlive(a), true);

  queue.push(a);
  queue.dispose();
  assert.equal(queue.size, 0, 'dispose 顺带清队列');
  // 解绑之后它就是一个普通数组：实体销毁不再自动出队（换局时表已废弃，本来就该扔掉）。
  queue.push(a);
  world.destroy(a);
  assert.equal(queue.size, 1, '钩子已解绑');
  queue.dispose();
});

test('EntityQueue：evictOldest(0) 清空并销毁，负数按 0 处理', () => {
  const world = new World();
  const queue = new EntityQueue(world);
  const a = world.spawn(Tag);
  const b = world.spawn(Tag);
  queue.push(a);
  queue.push(b);
  assert.equal(queue.evictOldest(-3), 2);
  assert.equal(queue.size, 0);
  assert.equal(world.entityCount, 0);
  queue.dispose();
});

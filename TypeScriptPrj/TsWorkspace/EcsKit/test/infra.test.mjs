/**
 * 基础设施测试：复用查询视图、chunk 释放、调度器计时、事件队列。
 *
 * 这四样都在"通用能力"这一层：没有实体语义，断言只按缓存/生命周期/计时的
 * 客观行为写，产品侧怎么用不在这份测试的射程内。
 */

import { strict as assert } from 'node:assert';
import test from 'node:test';

import {
  EventQueue,
  EcsScheduler,
  NULL_ENTITY,
  World,
  defineNumeric,
  defineObject,
  ecsContext,
} from '../build/index.js';

const Position = defineObject('infra.Position', () => ({ x: 0, z: 0 }));
const Speed = defineNumeric('infra.Speed', { value: 'f32' });
const Frozen = defineNumeric('infra.Frozen', {});

test('view：同集合复用同一个 QueryBase，顺序无关，none 条件也进缓存键', () => {
  const world = new World();
  const a = world.view([Position, Speed]);
  const b = world.view([Speed, Position]);
  assert.equal(a, b, '组件顺序不同必须命中同一个视图');

  const moving = world.view([Position, Speed], [Frozen]);
  assert.notEqual(moving, a, 'none 不同必须是不同的视图');
  assert.equal(world.view([Position, Speed], [Frozen]), moving);
  assert.equal(world.viewCount, 2);
  assert.throws(() => world.view([]), /至少需要一个 all 条件/);
});

test('view：新 archetype 出现后不需要重建视图就能查到新实体', () => {
  const world = new World();
  const view = world.view([Position]);
  const first = world.spawn(Position);
  assert.equal(view.count, 1);

  // 新签名（Position+Speed）会让 match() 的缓存作废，但视图实例必须继续有效
  const second = world.spawn(Position, Speed);
  assert.equal(world.view([Position]), view, '视图实例不变');
  assert.equal(view.count, 2);
  const seen = view.entities();
  assert.deepEqual(seen, [first, second]);
});

test('view：none 条件真的过滤掉带标签的实体', () => {
  const world = new World();
  const free = world.spawn(Position);
  const frozen = world.spawn(Position, Frozen);
  const moving = world.view([Position], [Frozen]);
  assert.deepEqual(moving.entities(), [free]);
  assert.equal(moving.count, 1);

  // 运行期加/删标签：视图跟着变，不用手动失效
  world.remove(frozen, Frozen);
  assert.deepEqual(moving.entities(), [free, frozen]);
});

test('chunk：删除最后一行也要清空对象列（否则组件对象被永久强引用）', () => {
  const world = new World();
  const payload = { big: new Array(8).fill(0) };
  const Body = defineObject('infra.Body', () => ({ big: [] }));
  const entity = world.spawn({ type: Body, value: payload });
  const archetype = world.archetypes().find((entry) => entry.signature.has(Body.id));
  assert.ok(archetype);
  const chunk = archetype.chunkAt(0);
  assert.equal(chunk.objectColumn(Body.id)[0], payload);

  assert.equal(world.destroy(entity), true);
  assert.equal(chunk.count, 0);
  assert.equal(chunk.objectColumn(Body.id)[0], undefined, '删掉的值不能留在列里');
  assert.equal(chunk.entities[0], NULL_ENTITY);
});

test('chunk：swap-remove 中间行时，被挪上来的对象引用仍然正确', () => {
  const world = new World();
  const Body = defineObject('infra.Body2', () => ({ tag: '' }));
  const a = world.spawn({ type: Body, value: { tag: 'a' } });
  const b = world.spawn({ type: Body, value: { tag: 'b' } });
  const c = world.spawn({ type: Body, value: { tag: 'c' } });
  const chunk = world.archetypes().find((entry) => entry.signature.has(Body.id)).chunkAt(0);

  world.destroy(b);
  assert.equal(chunk.count, 2);
  // c 被挪到 b 的位置
  assert.equal(world.get(c, Body).tag, 'c');
  assert.equal(chunk.objectColumn(Body.id)[2], undefined);
  assert.equal(world.isAlive(b), false);
  assert.equal(world.isAlive(a), true);
});

test('scheduler：未开 profile 不记账，开了按系统累计并可按序取出', () => {
  const world = new World();
  const scheduler = new EcsScheduler();
  let ticks = 0;
  scheduler.register({ id: 'b', order: 20, update: () => { ticks++; } });
  scheduler.register({ id: 'a', order: 10, update: () => { ticks++; } });
  scheduler.start(ecsContext(world, 0, 0, 1 / 60));

  scheduler.update(ecsContext(world, 0, 0, 1 / 60), 1 / 60);
  assert.deepEqual(scheduler.timings(), [], '默认不记账');
  assert.equal(ticks, 2);

  scheduler.profile = true;
  scheduler.update(ecsContext(world, 0, 1, 1 / 60), 1 / 60);
  const timings = scheduler.timings();
  assert.deepEqual(timings.map((entry) => entry.id), ['a', 'b'], '按 order 排序');
  for (const entry of timings) {
    assert.equal(entry.calls, 1);
    assert.ok(entry.totalMs >= 0 && entry.maxMs >= entry.lastMs - 1e-9);
  }

  scheduler.resetTimings();
  assert.deepEqual(scheduler.timings(), []);
  scheduler.stop(ecsContext(world, 0, 2, 1 / 60));
});

test('scheduler：系统之间自动 flush 命令缓冲，结构变更在边界结算', () => {
  const world = new World();
  const scheduler = new EcsScheduler();
  const Marker = defineNumeric('infra.Marker', {});
  scheduler.register({
    id: 'spawner',
    order: 10,
    update: (ctx) => {
      // 遍历里只能投递
      world.query(Position).chunks(() => {
        ctx.world.commands.spawn(Position, Marker);
      });
      assert.equal(world.view([Position, Marker]).count, 0);
    },
  });
  scheduler.start(ecsContext(world, 0, 0, 1 / 60));
  world.spawn(Position);
  scheduler.update(ecsContext(world, 0, 0, 1 / 60), 1 / 60);
  assert.equal(world.view([Position, Marker]).count, 1, '系统退出时应已结算');
});

test('EventQueue：FIFO 交付、清空、容量丢弃可观测', () => {
  const queue = new EventQueue(3);
  assert.equal(queue.push('a'), true);
  assert.equal(queue.push('b'), true);
  assert.equal(queue.push('c'), true);
  assert.equal(queue.push('d'), false);
  assert.equal(queue.size, 3);
  assert.equal(queue.dropped, 1);
  assert.equal(queue.capacity, 3);

  const seen = [];
  assert.equal(queue.drain((event) => seen.push(event)), 3);
  assert.deepEqual(seen, ['a', 'b', 'c']);
  assert.equal(queue.size, 0);

  // drain 里再 push 的新事件属于下一批
  queue.push(1);
  const second = [];
  queue.drain((event) => {
    second.push(event);
    if (event === 1) queue.push(2);
  });
  assert.deepEqual(second, [1]);
  assert.equal(queue.size, 1);
  assert.deepEqual(queue.peek(), 2);

  const out = [];
  assert.equal(queue.collect(out), 1);
  assert.deepEqual(out, [2]);
  assert.equal(queue.size, 0);
});

test('EventQueue：drain 重入与非法容量都直接报错', () => {
  const queue = new EventQueue();
  queue.push('x');
  assert.throws(
    () =>
      queue.drain(() => {
        queue.drain(() => {});
      }),
    /不允许重入/,
  );
  assert.throws(() => new EventQueue(0), /容量必须是正整数/);
});

test('World：销毁钩子里还能读到组件（拆表现要最后一份值）', () => {
  const world = new World();
  const Body = defineObject('infra.Body3', () => ({ tag: '' }));
  const entity = world.spawn({ type: Body, value: { tag: 'corpse' } });

  let seen = null;
  let aliveAtHook = null;
  const off = world.onEntityDestroyed((handle) => {
    aliveAtHook = world.isAlive(handle);
    seen = world.get(handle, Body).tag;
  });
  world.destroy(entity);
  off();

  assert.equal(aliveAtHook, true, '钩子触发时实体尚未摘行');
  assert.equal(seen, 'corpse');
  assert.equal(world.isAlive(entity), false);
  assert.equal(world.entityCount, 0);
});

test('World：销毁钩子里禁止同步改结构，但允许投递命令', () => {
  const world = new World();
  const entity = world.spawn(Position);
  const queued = [];
  world.onEntityDestroyed((handle) => {
    assert.throws(() => world.add(handle, Speed), /不能在 onEntityDestroyed 钩子里同步执行/);
    assert.throws(() => world.spawn(Position), /不能在 onEntityDestroyed 钩子里同步执行/);
    world.commands.spawn({ type: Position, value: { x: 5, z: 5 } });
    queued.push(handle);
  });

  world.destroy(entity);
  assert.equal(world.query(Position).count, 0, '投递的命令要等 flush');
  world.flush();
  assert.equal(world.query(Position).count, 1, 'flush 后命令生效');
  assert.equal(queued.length, 1);
});

test('World：销毁后句柄失效、版本递增、复用槽位不复活旧句柄', () => {
  const world = new World();
  const first = world.spawn(Position);
  world.destroy(first);
  assert.equal(world.isAlive(first), false);
  const second = world.spawn(Position);
  assert.notEqual(second, first);
  assert.equal(world.isAlive(first), false, '旧句柄版本对不上，不能复活');
  assert.equal(world.isAlive(second), true);
  assert.equal(world.entityCount, 1);
  assert.notEqual(world.view([Position]).firstEntity(), NULL_ENTITY);
});

/**
 * 吞吐基准：只回答两个问题——
 * 1. 本工程真实规模（10 敌 + 120 弹丸）跑一步要多少微秒；
 * 2. 结构变更（每帧生灭实体）在多大数量级上开始吃掉帧预算。
 *
 * 用法：node test/bench.mjs
 */

import { EcsScheduler, World, defineNumeric, defineObject, defineTag, ecsContext, withValue } from '../build/index.js';

const Position = defineObject('bench.Position', () => ({ x: 0, y: 0, z: 0 }));
const Velocity = defineObject('bench.Velocity', () => ({ x: 0, y: 0, z: 0 }));
const Health = defineObject('bench.Health', () => ({ hp: 100, max: 100, alive: true }));
const EnemyTag = defineTag('bench.EnemyTag');
const Bolt = defineNumeric('bench.Bolt', {
  x: 'f32', y: 'f32', z: 'f32', vx: 'f32', vz: 'f32', life: 'f32', damage: 'f32',
});

function makeScheduler() {
  const scheduler = new EcsScheduler();
  scheduler.register({
    id: 'move',
    order: 10,
    update(ctx, dt) {
      ctx.world.query(Position, Velocity).each((_e, pos, vel) => {
        pos.x += vel.x * dt;
        pos.z += vel.z * dt;
      });
    },
  });
  scheduler.register({
    id: 'bolts',
    order: 20,
    update(ctx, dt) {
      ctx.world.queryBuilder().withAll(Bolt).build().chunks((view) => {
        const x = view.num(Bolt, 'x');
        const z = view.num(Bolt, 'z');
        const vx = view.num(Bolt, 'vx');
        const vz = view.num(Bolt, 'vz');
        const life = view.num(Bolt, 'life');
        for (let row = 0; row < view.count; row++) {
          x[row] += vx[row] * dt;
          z[row] += vz[row] * dt;
          life[row] -= dt;
        }
      });
    },
  });
  scheduler.register({
    id: 'regen',
    order: 30,
    update(ctx, dt) {
      ctx.world.query(Health).each((_e, health) => {
        health.hp = Math.min(health.max, health.hp + 2 * dt);
      });
    },
  });
  return scheduler;
}

function timeIt(label, warmup, iterations, body) {
  for (let i = 0; i < warmup; i++) body(i);
  const start = process.hrtime.bigint();
  for (let i = 0; i < iterations; i++) body(i);
  const ns = Number(process.hrtime.bigint() - start);
  const perIteration = ns / iterations;
  console.log(
    `${label.padEnd(46)} ${(perIteration / 1000).toFixed(2)} µs/步  ` +
      `（${iterations} 步共 ${(ns / 1e6).toFixed(1)} ms）`,
  );
  return perIteration;
}

// ── 1. 本工程真实规模 ────────────────────────────────────────────────────
{
  const world = new World();
  for (let i = 0; i < 10; i++) {
    world.spawn(
      withValue(Position, { x: i * 3, y: 0, z: 0 }),
      withValue(Velocity, { x: 0.5, y: 0, z: -0.25 }),
      withValue(Health, { hp: 30, max: 30, alive: true }),
      EnemyTag,
    );
  }
  for (let i = 0; i < 120; i++) {
    world.spawn(withValue(Bolt, { x: 0, z: 0, vx: 12, vz: -6, life: 2, damage: 5 }));
  }
  const scheduler = makeScheduler();
  scheduler.start(ecsContext(world, 0, 0, 1 / 60));
  timeIt('真实规模：10 敌 + 120 弹丸 + 3 系统', 200, 20000, (tick) => {
    scheduler.update(ecsContext(world, tick / 60, tick, 1 / 60), 1 / 60);
  });
}

// ── 2. 规模上限：2 万实体 ────────────────────────────────────────────────
{
  const world = new World();
  for (let i = 0; i < 20000; i++) {
    world.spawn(
      withValue(Position, { x: i, y: 0, z: 0 }),
      withValue(Velocity, { x: 1, y: 0, z: 0 }),
      withValue(Health, { hp: 100, max: 100, alive: true }),
    );
  }
  const scheduler = makeScheduler();
  scheduler.start(ecsContext(world, 0, 0, 1 / 60));
  const stats = world.stats();
  console.log(`\n2 万实体：archetypes=${stats.archetypes} chunks=${stats.chunks} slots=${stats.slots}`);
  timeIt('2 万实体 × 3 系统', 20, 200, (tick) => {
    scheduler.update(ecsContext(world, tick / 60, tick, 1 / 60), 1 / 60);
  });
}

// ── 3. 结构变更吞吐：每步生灭 1000 个弹丸 ────────────────────────────────
{
  const world = new World();
  timeIt('结构变更：每步 spawn+destroy 1000 个弹丸', 10, 200, () => {
    for (let i = 0; i < 1000; i++) {
      const entity = world.spawn(withValue(Bolt, { x: 0, z: 0, vx: 1, vz: 1, life: 1, damage: 1 }));
      world.destroy(entity);
    }
  });
}

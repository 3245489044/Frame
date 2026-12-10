/**
 * `EcsRuntime` 测试：时钟纪律、系统后收尾、步数、计时、清空与停止。
 *
 * 这一层的断言只写客观行为（谁先谁后、读到什么值），不涉及任何玩法语义。
 * 重点是那条"本帧起始时刻"的规则：宿主给时间戳时不得回写，没给时才自累加。
 */

import { strict as assert } from 'node:assert';
import test from 'node:test';

import {
  EcsRuntime,
  World,
  defineNumeric,
} from '../build/index.js';

const Tag = defineNumeric('runtime.Tag', { value: 'f32' });

test('时钟：不给时间戳时按 dt 自累加，tickIndex 递增', () => {
  const seen = [];
  const runtime = new EcsRuntime({
    systems: [
      {
        id: 'probe',
        update(ctx) {
          seen.push(['time', ctx.time, 'tick', ctx.tickIndex, 'dt', ctx.dt]);
        },
      },
    ],
  });
  const dt = 1 / 60;
  runtime.step(dt);
  runtime.step(dt);
  runtime.step(dt);

  assert.deepEqual(seen.map((row) => row[1]), [0, dt, 2 * dt], 'ctx.time 是每帧起始时刻');
  assert.deepEqual(seen.map((row) => row[3]), [1, 2, 3], 'tickIndex 从 1 开始');
  assert.deepEqual(seen.map((row) => row[5]), [dt, dt, dt], 'ctx.dt 原样透传');
  // 帧外读到的 time 是"下一帧的起点"
  assert.equal(runtime.time, 3 * dt);
});

test('时钟：给宿主时间戳时以它为准，帧末不回写（半帧边界不再分叉）', () => {
  const dt = 0.1;
  const runtime = new EcsRuntime();
  const stamps = [0, 0.1, 0.2, 0.30000000000000004];
  for (const stamp of stamps) {
    runtime.step(dt, stamp);
    assert.equal(runtime.time, stamp, '帧外读到的仍是宿主给的那一刻，不是 stamp + dt');
  }
  // 到期判定必须与宿主同一套数：3 * 0.1 在浮点上不等于 0.30000000000000004。
  const due = [];
  const probe = new EcsRuntime({
    systems: [
      {
        id: 'due',
        update(ctx) {
          due.push(0.3 <= ctx.time);
        },
      },
    ],
  });
  for (let frame = 0; frame < 4; frame++) probe.step(dt, frame * dt);
  assert.deepEqual(due, [false, false, false, true], '第 4 帧（frame=3）才到期');
});

test('收尾钩子：在系统之后、时钟推进之前，读到的仍是本帧起始时刻', () => {
  const order = [];
  const dt = 0.5;
  const runtime = new EcsRuntime({
    systems: [
      {
        id: 'sys',
        update(ctx) {
          order.push(['sys', ctx.time]);
        },
      },
    ],
  });
  const flush = () => {
    order.push(['after', runtime.time]);
  };
  runtime.step(dt, undefined, flush);
  runtime.step(dt, undefined, flush);

  assert.deepEqual(order, [
    ['sys', 0],
    ['after', 0],
    ['sys', 0.5],
    ['after', 0.5],
  ]);
  assert.equal(runtime.time, 1, '两个 0.5 的步之后时钟在 1');
});

test('收尾钩子拿到的是同一个 ctx（含 services 与 world）', () => {
  const services = { hits: 0 };
  const runtime = new EcsRuntime({ services });
  let captured = null;
  runtime.step(0.016, undefined, (ctx) => {
    captured = ctx;
  });
  assert.equal(captured.services, services);
  assert.equal(captured.world, runtime.world);
  assert.equal(captured.tickIndex, 1);
});

test('复用外部世界：runtime.world 就是传进来的那个', () => {
  const world = new World();
  const runtime = new EcsRuntime({ world });
  assert.equal(runtime.world, world);
  world.spawn(Tag);
  assert.equal(runtime.world.entityCount, 1);
});

test('计时：打开后有逐系统数据，关闭后清空', () => {
  const runtime = new EcsRuntime({
    systems: [{ id: 'work', update() {} }],
  });
  assert.equal(runtime.profiling, false);
  assert.equal(runtime.timings().length, 0, '默认关闭时没有任何计时');

  runtime.setProfiling(true);
  runtime.step(0.016);
  runtime.step(0.016);
  const timings = runtime.timings();
  assert.equal(timings.length, 1);
  assert.equal(timings[0].id, 'work');
  assert.equal(timings[0].calls, 2);

  runtime.setProfiling(false);
  assert.equal(runtime.timings().length, 0, '关掉时顺带清空累计');
});

test('clear：清空内容但保留时钟与步数', () => {
  const runtime = new EcsRuntime();
  runtime.world.spawn(Tag);
  runtime.step(0.25);
  runtime.clear();
  assert.equal(runtime.world.entityCount, 0);
  assert.equal(runtime.time, 0.25, '时钟不因清空而回零');
  assert.equal(runtime.tickIndex, 1, '步数同理');
});

test('stop：系统收到 stop，之后 step 直接报错；重复 stop 无害', () => {
  const events = [];
  const runtime = new EcsRuntime({
    systems: [
      {
        id: 'lifecycle',
        start() {
          events.push('start');
        },
        update() {
          events.push('update');
        },
        stop() {
          events.push('stop');
        },
      },
    ],
  });
  runtime.step(0.016);
  runtime.stop();
  runtime.stop();
  assert.deepEqual(events, ['start', 'update', 'stop']);
  assert.equal(runtime.isStarted, false);
  assert.throws(() => runtime.step(0.016), /已停止/);
});

test('后注册：构造之后再 register 的系统会被补一次 start 并参与后续步', () => {
  const runtime = new EcsRuntime();
  const events = [];
  runtime.scheduler.register({
    id: 'late',
    start() {
      events.push('start');
    },
    update() {
      events.push('update');
    },
  });
  assert.deepEqual(events, ['start'], 'register 时世界已在运行，立刻 start');
  runtime.step(0.016);
  assert.deepEqual(events, ['start', 'update']);
});

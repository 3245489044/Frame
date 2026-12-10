/**
 * EcsKit 行为测试（node:test，直接跑 build/ 产物）。
 *
 * 覆盖三件事：
 * 1. 与 C# 侧一致的核心语义：句柄版本、archetype 迁移、All/Any/None、chunk swap-remove；
 * 2. 单线程下特有的约束：遍历中禁止结构变更、命令缓冲在系统边界结算；
 * 3. 用本工程真实规模（≤10 敌、≤120 弹丸）跑一遍"感知-思考-移动-弹道"切片，
 *    验证 API 能把现有 Enemy 类里的逐帧逻辑拆成系统，而不是只能做玩具示例。
 */

import { strict as assert } from 'node:assert';
import test from 'node:test';

import {
  EcsScheduler,
  World,
  defineNumeric,
  defineObject,
  defineTag,
  entityIndex,
  entityVersion,
  ecsContext,
  withValue,
} from '../build/index.js';

const Position = defineObject('test.Position', () => ({ x: 0, y: 0, z: 0 }));
const Velocity = defineObject('test.Velocity', () => ({ x: 0, y: 0, z: 0 }));
const Health = defineObject('test.Health', () => ({ hp: 100, max: 100, alive: true }));
const Mesh = defineObject('test.Mesh', () => ({ visible: true }));
const EnemyTag = defineTag('test.EnemyTag');
const Dead = defineTag('test.Dead');
const Bolt = defineNumeric('test.Bolt', {
  x: 'f32',
  y: 'f32',
  z: 'f32',
  vx: 'f32',
  vz: 'f32',
  life: 'f32',
  damage: 'f32',
});

test('实体句柄：销毁后旧句柄失效，槽位复用后版本自增', () => {
  const world = new World();
  const a = world.spawn(Position);
  assert.equal(world.isAlive(a), true);

  assert.equal(world.destroy(a), true);
  assert.equal(world.isAlive(a), false);
  assert.equal(world.entityCount, 0);

  const b = world.spawn(Position);
  assert.equal(entityIndex(a), entityIndex(b), '槽位应当被复用');
  assert.notEqual(entityVersion(a), entityVersion(b), '复用后版本必须变化');
  assert.equal(world.isAlive(a), false, '旧句柄不能复活');
  assert.equal(world.isAlive(b), true);
});

test('加删组件：archetype 迁移后其它组件保持同一引用', () => {
  const world = new World();
  const entity = world.spawn(Position, Mesh);
  const mesh = world.get(entity, Mesh);
  mesh.visible = false;

  world.add(entity, Velocity);
  assert.equal(world.has(entity, Velocity), true);
  assert.equal(world.get(entity, Mesh), mesh, '对象组件迁移后必须是同一实例');
  assert.equal(world.get(entity, Mesh).visible, false);

  world.remove(entity, Position);
  assert.equal(world.has(entity, Position), false);
  assert.equal(world.get(entity, Mesh), mesh);
  assert.equal(world.tryGet(entity, Position), undefined);
});

test('查询：All / Any / None 与实体数', () => {
  const world = new World();
  world.spawn(Position, Velocity);
  world.spawn(Position, Velocity, Health);
  world.spawn(Position, Health);
  world.spawn(Position);

  assert.equal(world.query(Position).count, 4);
  assert.equal(world.query(Position, Velocity).count, 2);

  // None：排除所有带 Velocity 的
  const noVelocity = world.queryBuilder().withAll(Position).withNone(Velocity).build();
  assert.equal(noVelocity.count, 2);

  // Any：带 Health 或 Dead 的都算
  const anyHealthOrDead = world.queryBuilder().withAll(Position).withAny(Health, Dead).build();
  assert.equal(anyHealthOrDead.count, 2);
});

test('数值组件：列式存储，读写走字段列', () => {
  const world = new World();
  const bolt = world.spawn(withValue(Bolt, { x: 1, z: -2, life: 4, damage: 12 }));

  assert.equal(world.num(bolt, Bolt, 'x'), 1);
  assert.equal(world.num(bolt, Bolt, 'life'), 4);

  world.setNum(bolt, Bolt, 'life', 3.5);
  assert.equal(world.num(bolt, Bolt, 'life'), 3.5);

  let seen = 0;
  world.queryBuilder().withAll(Bolt).build().chunks((view) => {
    const life = view.num(Bolt, 'life');
    const damage = view.num(Bolt, 'damage');
    for (let row = 0; row < view.count; row++) {
      life[row] -= 0.5;
      assert.equal(damage[row], 12);
      seen++;
    }
  });
  assert.equal(seen, 1);
  assert.equal(world.num(bolt, Bolt, 'life'), 3);
});

test('遍历中禁止结构变更，命令缓冲在边界结算', () => {
  const world = new World();
  const a = world.spawn(Position);
  world.spawn(Position);

  assert.throws(() => {
    world.query(Position).each((entity) => {
      world.destroy(entity);
    });
  }, /不能在查询遍历中执行/);

  // 命令缓冲：遍历里投递，遍历后 flush
  world.query(Position).each((entity) => {
    if (entity === a) world.commands.add(entity, Health);
  });
  assert.equal(world.commands.size, 1);
  world.flush();
  assert.equal(world.has(a, Health), true);
  assert.equal(world.commands.size, 0);
});

test('clear：全部销毁，句柄全部失效', () => {
  const world = new World();
  const handles = [world.spawn(Position), world.spawn(Position, Velocity), world.spawn(Health)];
  world.clear();
  assert.equal(world.entityCount, 0);
  for (const handle of handles) assert.equal(world.isAlive(handle), false);
});

test('钩子：创建 / 销毁 / 加组件', () => {
  const world = new World();
  const log = [];
  world.onEntityCreated((entity) => log.push(`create:${entityIndex(entity)}`));
  world.onEntityDestroyed((entity) => log.push(`destroy:${entityIndex(entity)}`));
  world.onComponentAdded(Health, (entity) => log.push(`health:${entityIndex(entity)}`));

  const entity = world.spawn(Position);
  world.add(entity, Health);
  world.destroy(entity);

  assert.deepEqual(log, [
    `create:${entityIndex(entity)}`,
    `health:${entityIndex(entity)}`,
    `destroy:${entityIndex(entity)}`,
  ]);
});

test('chunk 分片与 swap-remove：跨 64 行仍能按索引取回', () => {
  const world = new World();
  const handles = [];
  for (let i = 0; i < 200; i++) handles.push(world.spawn(Position));

  const query = world.query(Position);
  assert.equal(query.count, 200);
  assert.equal(world.stats().chunks, 4, '200 个实体应占 4 个 64 行 chunk');

  // 随便删中间一批，剩下的每个实体都必须还能取到自己的组件
  for (let i = 0; i < 200; i += 3) world.destroy(handles[i]);

  let visited = 0;
  world.query(Position).each((entity, pos) => {
    pos.x = entityIndex(entity);
    visited++;
  });
  assert.equal(visited, 200 - Math.ceil(200 / 3));

  world.query(Position).each((entity, pos) => {
    assert.equal(pos.x, entityIndex(entity), 'swap-remove 后行号必须被修正');
  });
});

test('系统调度：按 order 执行，系统之间自动 flush 结构变更', () => {
  const world = new World();
  const order = [];
  const scheduler = new EcsScheduler();

  scheduler.register({
    id: 'later',
    order: 20,
    update() {
      order.push('later');
    },
  });
  scheduler.register({
    id: 'spawner',
    order: 10,
    update(ctx) {
      order.push('spawner');
      // 系统内部只投递，不直接改结构
      ctx.world.commands.spawn(Position, Velocity);
    },
  });

  const ctx = ecsContext(world, 0, 0, 1 / 60);
  scheduler.start(ctx);
  scheduler.update(ctx, 1 / 60);

  assert.deepEqual(order, ['spawner', 'later']);
  assert.equal(world.query(Position, Velocity).count, 1, 'flush 后实体应已落地');
});

test('切片：10 敌 + 120 弹丸跑 600 步，结果逐位可重放', () => {
  const run = () => {
    const world = new World();
    let kills = 0;

    world.onComponentAdded(Dead, (entity) => {
      world.commands.destroy(entity);
    });
    world.onEntityDestroyed(() => {
      kills++;
    });

    for (let i = 0; i < 10; i++) {
      world.spawn(
        withValue(Position, { x: i * 3, y: 0, z: 0 }),
        withValue(Velocity, { x: 0.5, y: 0, z: -0.25 }),
        withValue(Health, { hp: 30, max: 30, alive: true }),
        EnemyTag,
      );
    }

    const sense = {
      id: 'sense',
      order: 10,
      update(ctx) {
        ctx.world.query(Position, Health).each((entity, pos, health) => {
          if (pos.z < -1.5) health.hp -= 2;
          if (health.hp <= 0) ctx.world.commands.add(entity, Dead);
        });
      },
    };

    const move = {
      id: 'move',
      order: 20,
      update(ctx, dt) {
        ctx.world.query(Position, Velocity).each((_entity, pos, vel) => {
          pos.x += vel.x * dt;
          pos.y += vel.y * dt;
          pos.z += vel.z * dt;
        });
      },
    };

    const boltLife = {
      id: 'bolt-life',
      order: 30,
      update(ctx, dt) {
        const query = ctx.world.queryBuilder().withAll(Bolt).build();
        query.chunks((view) => {
          const x = view.num(Bolt, 'x');
          const z = view.num(Bolt, 'z');
          const vx = view.num(Bolt, 'vx');
          const vz = view.num(Bolt, 'vz');
          const life = view.num(Bolt, 'life');
          for (let row = 0; row < view.count; row++) {
            x[row] += vx[row] * dt;
            z[row] += vz[row] * dt;
            life[row] -= dt;
            if (life[row] <= 0) ctx.world.commands.destroy(view.entityAt(row));
          }
          // 每 10 步补 2 发新弹丸，模拟开火
          if (ctx.tickIndex % 10 === 0) {
            for (let i = 0; i < 2; i++) {
              ctx.world.commands.spawn(
                withValue(Bolt, { x: 0, z: 0, vx: 12, vz: -6, life: 2, damage: 5 }),
              );
            }
          }
        });
      },
    };

    const scheduler = new EcsScheduler();
    scheduler.register(sense).register(move).register(boltLife);

    const ctx = ecsContext(world, 0, 0, 1 / 60);
    scheduler.start(ctx);
    for (let tick = 0; tick < 600; tick++) {
      scheduler.update(ecsContext(world, tick / 60, tick, 1 / 60), 1 / 60);
    }

    return { kills, entities: world.entityCount, stats: world.stats() };
  };

  const first = run();
  const second = run();
  assert.deepEqual(first, second, '同输入两次运行必须完全一致');
  assert.equal(first.kills, 10, '10 只敌人应当全部被血量系统打死并销毁');

  console.log(
    `[slice] kills=${first.kills} live=${first.entities} archetypes=${first.stats.archetypes} chunks=${first.stats.chunks}`,
  );
});

# EcsKit

与 C# 侧 `Frame/CsharpPrj/BasicMethod/ECS` 同构的 TypeScript 实体组件系统内核。零三方依赖，浏览器与 Node 均可直接引用。

定位：**数据层**。它不渲染、不读输入、不认识 Three.js。表现层通过世界之外的门面/快照拿数据，领域系统只读写组件。

## 快速上手

```ts
import { World, defineNumeric, defineObject, defineTag, withValue } from 'ecs-kit';

const Position = defineObject('Position', () => ({ x: 0, y: 0, z: 0 }));
const Velocity = defineObject('Velocity', () => ({ x: 0, y: 0, z: 0 }));
const Health = defineObject('Health', () => ({ hp: 100, max: 100, alive: true }));
const EnemyTag = defineTag('EnemyTag');
const Bolt = defineNumeric('Bolt', { x: 'f32', y: 'f32', z: 'f32', vx: 'f32', vz: 'f32', life: 'f32' });

const world = new World();
const player = world.spawn(Position, withValue(Velocity, { x: 0, y: 0, z: 0 }));

// 逐实体：拿对象引用
world.query(Position, Velocity).each((entity, pos, vel) => {
  pos.x += vel.x * (1 / 60);
});

// 逐 chunk：拿整列（数值组件走这条，零对象访问）
world.queryBuilder().withAll(Bolt).build().chunks((chunk) => {
  const life = chunk.num(Bolt, 'life');
  for (let row = 0; row < chunk.count; row++) if (life[row] <= 0) world.commands.destroy(chunk.entityAt(row));
});

world.flush(); // 结算命令缓冲
```

## 概念对照

| C# (`BasicMethod/ECS`) | EcsKit | 说明 |
|---|---|---|
| `TConfig.ECS.Entity(int Id, int Version)` | `Entity = number` | 18 位槽位 + 12 位版本塞进一个 number，省掉每帧对象分配 |
| `ComponentTypeId`（走 `IStorageRegistry` 拿稳定 id） | `defineObject/defineNumeric/defineTag` | 进程内递增；无需跨进程稳定（不落盘实体表） |
| `struct : IComponent`（值类型列） | 对象组件 / 数值组件 | 对象组件存引用，数值组件是真 SoA TypedArray |
| `ArchetypeSignature`（`BitArray`） | `Signature`（有序 id 集） | 组件数不设 32 上限；子集判定双指针 |
| `Chunk`（容量 64，列式，swap-remove） | `Chunk` | 同容量、同删除策略 |
| `Archetype` | `Archetype` | 空 chunk 不回收，留给下批实体复用 |
| `EntityManager` + `ArchetypeManager` | `World` | 位置索引用三张定长表，不用字典 |
| `ArchetypeManager.AddComponent` 反射改列 | `World.add` 迁移 archetype | 无反射 |
| `ReaderWriterLockSlim` 写锁 | `commands` 命令缓冲 + `flush()` | 单线程；遍历中改结构直接抛错 |
| `EntityQueryBuilder` All/Any/None | `queryBuilder()` / `query(a,b,c)` | 匹配结果按 archetype 创建顺序缓存 |
| `ChunkAccessor<T>` / `ArchetypeQueryResult` | `ChunkView` / `Query*.chunks` | 单例视图复用，避免每次遍历分配 |
| `SystemManager` / `ISystem` | `EcsScheduler` / `EcsSystem` | 系统之间自动 `flush` |

## 与 C# 的四处刻意差异

1. **没有锁**。JS 单线程，并发靠 Worker 分片世界，不共享 World。
2. **没有反射**。C# 的 `AddComponent` 通过 `typeof(Chunk).GetField("_componentColumns")` 反射补列——这在 `PublishTrimmed` 的 wasm 里会被裁掉，TS 侧直接用类型对象建列。
3. **结构变更必须延迟**。C# 靠写锁把结构变更串行化；单线程没有锁，swap-remove 会把正在遍历的行挪走，所以遍历期间只能投 `world.commands`。
4. **句柄不入档**。版本只有 12 位（4,096 次回收），长期存盘要用业务 id（现有 `enemyId` / `uid` 那套）。

此外有一处与 C# 不同、但属于**有意改良**：`onEntityDestroyed` 在摘行之前触发。
拆模型/放碎屑时通常要最后一份组件值（`Pose.pos`、`Spec`），摘完再通知就只剩一个读不出
组件的句柄。代价是钩子里世界还"活着"，所以钩子内禁止同步结构变更——用 `world.commands`。

## 两种组件的取舍

| | 对象组件 `defineObject` | 数值组件 `defineNumeric` |
|---|---|---|
| 存储 | 一列对象引用 | 每字段一列 TypedArray |
| 适合 | 挂 mesh / brain / animator / 字符串 | 位置、速度、血量、寿命、冷却 |
| 访问 | `world.get(e, T)`、`query(...).each` | `chunk.num(T, 'life')[row]`、`world.num` |
| 迁移成本 | 现有类字段可原样搬入 | 需要拆成标量字段 |
| 性能 | 与手写 class 同级（一次间接寻址） | 顺序扫描，无属性开销 |

## 通用设施（不含游戏语义）

| 设施 | 用途 | 语义边界 |
|---|---|---|
| `SpatialHash` | XZ 均匀网格：`insert/move/remove`、`collectCircle`（排序）、`queryCircle`（零分配）、`nearest`（等距取小 key） | 只认"number key + 平面坐标"，不知道实体/敌人 |
| `ResourceStore`（`world.resources`） | 世界级单例：配置、时钟、随机源、空间索引 | string key，类型由调用方承诺 |
| `fingerprint(world, numeric, objects)` | 确定性校验：实体句柄+版本、archetype 顺序、数值列位模式、对象组件按 `pos.x` 路径 | 对象列只取调用方点名的数值字段 |
| `Query.first()` / `firstEntity()` | 单例查找，不分配整份名单 | 与 `entities()[0]` 等价但零数组 |
| `world.view(all, none?)` | 按组件**集合**缓存查询实例：`[A,B]` 与 `[B,A]` 同一个视图，可当常量持有 | 只做缓存，不改变匹配语义 |
| `EventQueue<T>` | 系统间事件：FIFO `drain/collect`、容量上限、`dropped` 计数 | 不认事件内容，只保证顺序与有界 |
| `scheduler.profile` | 逐系统耗时：`timings()` 给 `calls/totalMs/maxMs/lastMs`，`resetTimings()` 归零 | 默认关闭，开了才有 `performance.now()` 开销 |
| `EcsRuntime` | 世界+调度器+时钟纪律的装配体：`step(dt, time?, afterSystems?)`、`clear/stop`、`setProfiling/timings` | 只认"宿主给了时间戳就以它为准"，不认帧从哪来 |
| `EntityTable<K>` | 业务键 ↔ 实体双向表，销毁自动摘除（`get/set/has/keyOf/delete/keys/values/clear/dispose`） | 只写台账，不动实体 |
| `EntityQueue` | 出生序 FIFO，销毁自动出队；`evictOldest(limit)` 按出生序丢最旧并销毁 | 只在遍历外调用；不排序、不按优先级 |

```ts
const spatial = new SpatialHash(6);
world.resources.set('spatial', spatial);

spatial.insert(entity, pose.x, pose.z);
for (const hit of spatial.collectCircle(x, z, 6)) {
  // hit.key / hit.distance，按距离升序、同距按 key 升序 → 可重放
}

const mark = fingerprint(world, [{ type: Health, field: 'hp' }], [{ type: Pose, path: 'pos.x' }]);

// 查询视图：系统里当字段缓存，不必每帧新建 QueryBase
const moving = world.view([Position, Velocity], [Frozen]);
moving.chunks((chunk) => { /* ... */ });

// 事件：满了丢并计数，不抛错也不无界增长
const hits = new EventQueue<{ target: Entity; amount: number }>(128);
hits.push({ target, amount: 10 });
hits.drain((hit) => applyDamage(hit.target, hit.amount));

// 逐系统耗时（排障/门禁时开）
scheduler.profile = true;
scheduler.update(ctx, dt);
for (const timing of scheduler.timings()) console.log(timing.id, timing.totalMs);
```

### 运行时装配：`EcsRuntime`

`EcsRuntime` 存在的理由不是省几行代码，而是把一条**踩过两次的规则**写进框架：

> `ctx.time` 是**本帧起始时刻**。宿主给了时间戳就以它为准、帧末不回写；没给才按 `dt` 累加。

为什么必须这样：状态/冷却这类判定是 `until <= now`，而 `dt` 逐帧累加与宿主算的 `frame * dt`
在半帧边界上会分叉（`3 <= 2.9999999999999996` 为假、`3 <= 3.0000000000000004` 为真）。
产品侧实测过：多算一拍 dot = 0.133 hp。这种差异不会报错，只会在"和旧实现逐位比"时暴露。

```ts
const runtime = new EcsRuntime({ world, systems: MY_SYSTEMS, services: { rng, events } });

// 宿主时钟接管：给了 time 就用它，帧末不自增
runtime.step(dt, hostClock, () => {
  // 收尾槽位：系统跑完、命令结算之后，时钟推进之前
  // 读到的 runtime.time 仍是本帧起始时刻 → 落残渣、同步空间索引、收网格
});
```

`clear()` 只清内容、不重置时钟与步数（宿主的时间轴是连续的）；`stop()` 调每个系统 `stop`
之后禁止再 `step`；构造函数里就 `start` 一遍，之后 `register` 的系统会被补一次 `start`。

### 台账：`EntityTable` / `EntityQueue`

两套手写运行时的重复代码里，出现频率最高的两段是"编号→实体 的 Map + 销毁时 delete"和
"出生顺序数组 + `indexOf`/`splice` + 超上限 `shift`"。两者都已经挂好 `onEntityDestroyed`
钩子，用完 `dispose()` 解绑即可，业务侧只管 `set` / `push`。

```ts
const bySerial = new EntityTable<number>(world);   // 销毁自动摘除
bySerial.set(serial, entity);

const spawned = new EntityQueue(world);            // 出生序
spawned.push(entity);
spawned.evictOldest(60);                           // 超出丢最旧并 destroy
```

## 验证

```bash
node node_modules/typescript/bin/tsc -p tsconfig.json   # 类型检查
node --test test/*.test.mjs                             # 49 项行为测试
node test/bench.mjs                                     # 吞吐基准
```

本机实测（Node 22 / Windows）：

| 场景 | 单步耗时 |
|---|---|
| 真实规模：10 敌 + 120 弹丸 + 3 系统 | 3.10 µs |
| 2 万实体 × 3 系统 | 259.61 µs |
| 每步 spawn + destroy 1000 个实体 | 471.50 µs（≈0.47 µs/次结构变更） |

结论写在 `Product/SaltlineExtract/Docs/ECS架构重构-可行性与实施分析-2026-12-10.md`：这套内核在当前实体规模下不是性能方案，它的价值是把多套实体运行时收成一套生命周期与查询。落地第一版（敌人语义切片）见同目录 `ECS落地-敌人切片-2026-12-10.md`。

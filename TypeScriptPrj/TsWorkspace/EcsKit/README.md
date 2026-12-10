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

```ts
const spatial = new SpatialHash(6);
world.resources.set('spatial', spatial);

spatial.insert(entity, pose.x, pose.z);
for (const hit of spatial.collectCircle(x, z, 6)) {
  // hit.key / hit.distance，按距离升序、同距按 key 升序 → 可重放
}

const mark = fingerprint(world, [{ type: Health, field: 'hp' }], [{ type: Pose, path: 'pos.x' }]);
```

## 验证

```bash
node node_modules/typescript/bin/tsc -p tsconfig.json   # 类型检查
node --test test/world.test.mjs test/extensions.test.mjs # 19 项行为测试
node test/bench.mjs                                      # 吞吐基准
```

本机实测（Node 22 / Windows）：

| 场景 | 单步耗时 |
|---|---|
| 真实规模：10 敌 + 120 弹丸 + 3 系统 | 3.10 µs |
| 2 万实体 × 3 系统 | 259.61 µs |
| 每步 spawn + destroy 1000 个实体 | 471.50 µs（≈0.47 µs/次结构变更） |

结论写在 `Product/SaltlineExtract/Docs/ECS架构重构-可行性与实施分析-2026-12-10.md`：这套内核在当前实体规模下不是性能方案，它的价值是把多套实体运行时收成一套生命周期与查询。落地第一版（敌人语义切片）见同目录 `ECS落地-敌人切片-2026-12-10.md`。

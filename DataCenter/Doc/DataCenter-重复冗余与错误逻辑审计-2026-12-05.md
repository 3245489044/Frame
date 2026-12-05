# DataCenter 重复逻辑、冗余逻辑与错误逻辑审计

- 日期：2026-12-05
- 范围：`Frame/DataCenter` 下 9 个 C# 项目及共享 `GlobalUsings`，151 个手写 `.cs` 文件，约 17,464 行；不含 `obj`、`BuildOutput`、二进制和自动生成代码。
- 方法：源码静态审查，并追踪 `D:\Project\Main` 内必要的调用点、契约、测试和相邻基础库实现。
- 限制：未构建、未运行测试、未做并发/故障注入复现。下文“确认”指代码路径和触发条件可由静态证据直接推出；“风险”指还依赖键规范、部署方式、外部实现或所有权约定。
- 本次只新增本文档，未修改产品代码。

## 1. 结论摘要

优先处理以下八组问题：

1. 字段级重算起点把目标字段也映射到 `FromProductId`，会扩大失效面；无邻接的已登记字段还会被误报未登记。
2. `StateCenter` 的普通写与 scope 事务/Store 写落在不同载体，枚举投影又丢弃 scope 内裸键，状态图会缺节点。
3. `ReadModelHost` 每次把新装箱的 `CacheKey` 交给按引用标识键的 `ConditionalWeakTable`，缓存和命中率诊断实际失效。
4. 切片事务回滚与提交共用 `OnTransactionIdle`，回滚后仍可能写提交行；相对路径与规范化绝对路径不一致，导致引用补写找不到源。
5. 标准表达式读取在缺少 `rows/items` 时可递归调用自身；混合 `all/any` 形态会留下被运行期忽略的第二个条件。
6. 图查询的 `maxDepth`、投影 `Scope` 未真正生效；Q6 查询会写入新的追溯记录并改变下一次查询结果。
7. 跨代 Diff 只比较产品版本，且宿主没有持续登记旧快照，既有测试要求的字段/边变化无法被识别。
8. 标准 C9/C11/C13 等判据存在负下标漏检、场景作用域串用和场景投影漏遍历，形成“校验全绿、运行期失败”的盲区。

统计口径：本文列出 34 组已定位的行为问题、9 组重复/冗余，以及 7 项需外部约定确认的风险。各组可能包含多个文件或多个触发路径，不等同于 50 个独立缺陷。

## 2. 错误逻辑与行为缺陷

### 2.1 数据流图、血缘与重算

#### DC-E01｜高｜字段级重算起点方向错误

位置：[RecomputePlanner.cs:36-53](file:///D:/Project/Main/Frame/DataCenter/DataCenter.Core/Dataflow/RecomputePlanner.cs#L36-L53)

`PlanFromField` 对 `FromFields` 和 `ToFields` 都做匹配，但选中后一律取 `e.FromProductId`。当目标字段只出现在 `ToFields` 时，起点应是 `ToProductId`；当前会把上游当作起点，沿反向影响面扩散。

此外，起点只从边推导。已登记产品的 `OutFields/InFields` 中存在该字段、但没有任何邻接边时，`roots.Length == 0`，返回 `field-not-registered`，把“无依赖边”误报成“字段未登记”。

影响：字段级增量重算多算、错算，且合法的孤立字段无法得到仅含自身的计划。

#### DC-E02｜中｜Q1 的 `maxDepth` 没有参与查询

位置：[GraphQuery.cs:44-62](file:///D:/Project/Main/Frame/DataCenter/DataCenter.Core/Dataflow/GraphQuery.cs#L44-L62)；契约：[IGraphQuery.cs:81-82](file:///D:/Project/Main/Frame/DataCenter/DataCenter.Protocol/Dataflow/IGraphQuery.cs#L81-L82)

`depthBudget` 只用于计算 `truncated = ... || depthBudget < 1`，没有用于节点遍历、边筛选或截断。正数 `maxDepth` 实际不限制深度，`maxDepth=0` 也不会按注释使用模式预算，反而直接产生 `truncated=true`。

影响：调用方要求浅子图时仍得到全部节点和边；状态码还可能与实际截断原因不符。

#### DC-E03｜中｜字段血缘将按序配对的字段数组展开成笛卡尔积

位置：[GraphQuery.cs:88-98](file:///D:/Project/Main/Frame/DataCenter/DataCenter.Core/Dataflow/GraphQuery.cs#L88-L98)；配对约定：[TopologyLineage.cs:3-6](file:///D:/Project/Main/Frame/DataCenter/DataCenter.Protocol/Dataflow/TopologyLineage.cs#L3-L6)、[DeclarativeTopologyLineage.cs:57-71](file:///D:/Project/Main/Frame/DataCenter/DataCenter.Core/Dataflow/DeclarativeTopologyLineage.cs#L57-L71)

拓扑声明 `derives=a->c;b->d` 会生成 `FromFields=[a,b]`、`ToFields=[c,d]`，其语义是同序配对。Q3 却遍历全部 `FromFields × ToFields`，额外生成 `a->d`、`b->c` 假链。

影响：字段血缘出现声明中不存在的关系，进而影响影响面解释和审计证据。

#### DC-E04｜中｜跨代 Diff 漏掉产品形状和边变化

位置：[GraphQuery.cs:124-134](file:///D:/Project/Main/Frame/DataCenter/DataCenter.Core/Dataflow/GraphQuery.cs#L124-L134)；既有期望：[DataflowQueryTests.cs:99-118](file:///D:/Project/Main/Environment/CentralTest/Frame/CSharpTest/Operation.Tests/DataCenter.Tests/DataflowQueryTests.cs#L99-L118)

`changed` 只比较同 ID 产品的 `Version`，没有比较字段、层、角色、依赖、迁移，也完全没有比较声明边。测试明确要求“同版本但字段和边形状变化也必须可见”，当前实现不满足该判据。

影响：声明漂移但版本未递增时，Q5 返回 `Ok` 且 `Changed` 为空。

#### DC-E05｜中｜生产装配没有持续登记跨代快照

位置：[GraphQuery.cs:33-42](file:///D:/Project/Main/Frame/DataCenter/DataCenter.Core/Dataflow/GraphQuery.cs#L33-L42)、[DataCenterHost.cs:380-387](file:///D:/Project/Main/Frame/DataCenter/DataCenter.Hosting/Hosting/DataCenterHost.cs#L380-L387)

构造函数只登记当前代；`RegisterSnapshot` 的其他调用主要见于测试。宿主每次 BuildRoot 都创建新的 `GraphQuery`，但没有把旧代 `GraphSchemaSpec` 迁移或登记到新实例。

影响：即使补齐 DC-E04 的比较逻辑，生产中的跨代 Q5 仍通常返回 `generation-snapshot-unavailable`。需要明确快照应保存在宿主、查询实例还是独立存储。

#### DC-E06｜中｜Q6 查询会污染下一次 Q6 的“最近记录”

位置：[ProvenanceTappedQuery.cs:82-86](file:///D:/Project/Main/Frame/DataCenter/DataCenter.Core/Dataflow/ProvenanceTappedQuery.cs#L82-L86)、[GraphQuery.cs:137-144](file:///D:/Project/Main/Frame/DataCenter/DataCenter.Core/Dataflow/GraphQuery.cs#L137-L144)

装饰器在每次 `Provenance` 查询后追加一条 Q6 记录；`GraphQuery.Provenance` 总返回 `records[^1]`。连续查询两次后，最近记录会从原始业务写入变成 `graph-query:Q6`。

影响：读操作改变被读数据，追溯结果不能稳定表示“最近业务写入”。应区分查询审计与业务 provenance，或让 Q6 选择非查询记录。

#### DC-E07｜中｜普通子图查询边被改写成“观测边”，并覆盖声明边

位置：[ProvenanceTappedQuery.cs:34-38](file:///D:/Project/Main/Frame/DataCenter/DataCenter.Core/Dataflow/ProvenanceTappedQuery.cs#L34-L38)、[ProvenanceStore.cs:38-47](file:///D:/Project/Main/Frame/DataCenter/DataCenter.Core/Dataflow/ProvenanceStore.cs#L38-L47)、[DataflowEdgeSet.cs:19-30](file:///D:/Project/Main/Frame/DataCenter/DataCenter.Core/Dataflow/DataflowEdgeSet.cs#L19-L30)

Q1 返回的是声明/观测混合边，装饰器却把其中 `derives/aggregates` 全部交给 `Record`；Store 又无条件改为 `Observed`。这些同 ID 边随后在统一读视图中覆盖原声明边。

影响：仅执行一次查询，就会产生并非实际写入观测到的 `observed` 证据，违反“只记录实际发生依赖”的端口契约。

#### DC-E08｜中｜provenance 未校验端点闭合，查询、规划和投影口径不一致

位置：契约 [IProvenanceStore.cs:35-43](file:///D:/Project/Main/Frame/DataCenter/DataCenter.Protocol/Dataflow/IProvenanceStore.cs#L35-L43)、实现 [ProvenanceStore.cs:38-47](file:///D:/Project/Main/Frame/DataCenter/DataCenter.Core/Dataflow/ProvenanceStore.cs#L38-L47)、规划 [RecomputePlanner.cs:68-73](file:///D:/Project/Main/Frame/DataCenter/DataCenter.Core/Dataflow/RecomputePlanner.cs#L68-L73)、投影 [LineageProjector.cs:118-125](file:///D:/Project/Main/Frame/DataCenter/DataCenter.Core/Dataflow/LineageProjector.cs#L118-L125)

契约要求“越权端点抛错”，实现只校验边种类。规划器把边端点直接加入节点集，因此未知产品可以进入计划；投影器稍后又对未知目标产品抛错。

影响：非法观测数据可进入查询和重算，却在图投影时才失败，各读面行为不一致。

#### DC-E09｜中｜图投影请求的 `Scope` 只写入元数据，不过滤内容

位置：[LineageProjector.cs:30-38](file:///D:/Project/Main/Frame/DataCenter/DataCenter.Core/Dataflow/LineageProjector.cs#L30-L38)、[LineageProjector.cs:78-90](file:///D:/Project/Main/Frame/DataCenter/DataCenter.Core/Dataflow/LineageProjector.cs#L78-L90)；请求契约：[IGraphProjector.cs:5-12](file:///D:/Project/Main/Frame/DataCenter/DataCenter.Protocol/Dataflow/IGraphProjector.cs#L5-L12)

`SelectProducts` 只处理 `ProductIds`，`request.Scope` 仅用于 `WithMetadata("scope", ...)`。

影响：指定目标分区仍返回全部产品，元数据却声称是请求的 scope，形成“看似已过滤”的错误结果。

#### DC-E10｜中｜漂移比较和指纹漏掉部分声明字段

位置：[DeclarativeGraphComposer.cs:436-444](file:///D:/Project/Main/Frame/DataCenter/DataCenter.Core/Dataflow/DeclarativeGraphComposer.cs#L436-L444)、[DeclaredGraphFingerprint.cs:46-60](file:///D:/Project/Main/Frame/DataCenter/DataCenter.Core/Dataflow/DeclaredGraphFingerprint.cs#L46-L60)

产品形状比较只比较字段名，漏掉 `FieldSpec.Type/Required`、`DependsOn`、`Migration`；指纹纳入了 `DependsOn`，但漏掉 `Migration`。

影响：字段类型/必填性或迁移变化可能被 `DeclarativeGraphComposer.Diff` 判为零漂移；迁移声明变化也可能不改变版本指纹。两份“是否漂移”的判断口径也不一致。

#### DC-E11｜低/中｜产品图 JSON 的类型错误被静默归一化

位置：[ProductGraphDocument.cs:146-184](file:///D:/Project/Main/Frame/DataCenter/DataCenter.Core/Dataflow/ProductGraphDocument.cs#L146-L184)

`version:"x"`、错误的 `level/role/idempotency` 类型会返回 null 或默认值；非数组、数组中的非字符串项会变成空集或被跳过。文件注释要求类型不符显式报错，但实际读取采用静默降级。

影响：声明拼写或结构错误被隐藏，后续表现为默认版本、空字段或产品缺失。

### 2.2 状态中心、读模型与宿主

#### DC-E12｜高｜根单元与 scope 单元双载体导致投影漏键和同 URI 竞争

位置：[StateCenter.cs:97-121](file:///D:/Project/Main/Frame/DataCenter/DataCenter.Core/Core/StateCenter.cs#L97-L121)、[StateCenterEntrySource.cs:31-67](file:///D:/Project/Main/Frame/DataCenter/DataCenter.Core/Projection/StateCenterEntrySource.cs#L31-L67)

非事务 `StateCenter.Write` 将 `ns:scope:key` 写入根单元；`GetOrCreateScope` 和 `BeginTransaction(scope)` 写子单元，注释已明确“两个 API 载体不同、跨 API 不互通”。但枚举器对子单元中的裸键仍要求能用三段式 `ns:scope:key` 拆分，否则只增加 `unparsed` 并丢弃。

影响：

- scope Store 或 scope 事务写入的普通键不会进入状态图；
- 同一逻辑全键若同时存在于根和子单元，会生成相同图坐标并竞争同一 URI；
- `unparsed` 只计数，不提供具体键，难以定位缺失数据。

这不是单纯“兼容层冗余”，而是已经影响投影完整性的双真源问题。

#### DC-E13｜高（并发条件）｜先写存储、后取版本发布，事件顺序可能与最终存储分叉

位置：[StateCenter.cs:183-185](file:///D:/Project/Main/Frame/DataCenter/DataCenter.Core/Core/StateCenter.cs#L183-L185)、[StateSubscriptionHub.cs:71-85](file:///D:/Project/Main/Frame/CsharpPrj/Share/Foundations/StateManagement/StateStorage/Core/StateSubscriptionHub.cs#L71-L85)

同键并发写时，两个线程先完成底层 `Set`，再进入版本锁。后落库的线程可能先取得较低版本，先落库的线程后取得较高版本。Hub 只保证版本号单调，不保证事件携带的值等于该版本对应存储值。

影响：以“最后事件版本”更新的投影可能得到与真源不同的值。若所有写线程被外部串行化，则该问题不成立；需要核实生产写路径是否已保证同键顺序。相同模式也存在于 `StateTransaction` 的先提交后发布路径，本次未展开。

#### DC-E14｜高｜读模型缓存键每次都是新的装箱对象，缓存实际不命中

位置：[ReadModelHost.cs:30-31](file:///D:/Project/Main/Frame/DataCenter/DataCenter.Core/ReadModel/ReadModelHost.cs#L30-L31)、[ReadModelHost.cs:60-64](file:///D:/Project/Main/Frame/DataCenter/DataCenter.Core/ReadModel/ReadModelHost.cs#L60-L64)、[ReadModelHost.cs:117-121](file:///D:/Project/Main/Frame/DataCenter/DataCenter.Core/ReadModel/ReadModelHost.cs#L117-L121)、[VersionedSnapshotCache.cs:25-38](file:///D:/Project/Main/Frame/CsharpPrj/Share/Foundations/StateManagement/VersionedSnapshotCache.cs#L25-L38)

`CacheKey` 是 `record struct`。每次读取都 `new CacheKey(...)`，随后装箱为 `object` 传给 `ConditionalWeakTable<object, Entry>`。该表以对象引用标识键，不使用 record 的值相等；不同调用产生不同装箱对象，旧条目无法被下一次读取找到。

影响：同 owner、同参数、同版本的连续读取仍重复执行 projector；`WasCacheHit` 也因再次创建新键而通常为 false。owner 隔离和参数指纹的设计意图均未通过当前键载体实现。

补充：`ReadModelSpec` 规定 `Ttl` 模式必须提供正数 TTL，但 Host 对所有模式使用 `spec.TtlMs ?? 0`。`None + ttl=null` 在缓存键修复后仍需明确是“不缓存”还是“零 TTL 的同 tick 缓存”，不能沿用当前模糊语义。

#### DC-E15｜中｜`ReleaseScope` 只移除字典项，不退订底层 cell

位置：[StateCenter.cs:262-285](file:///D:/Project/Main/Frame/DataCenter/DataCenter.Core/Core/StateCenter.cs#L262-L285)、[StateStore.cs:123-135](file:///D:/Project/Main/Frame/DataCenter/DataCenter.Core/Core/StateStore.cs#L123-L135)

`StateStore.Dispose` 才会解绑 `DataChanged`。`ReleaseScope` 丢弃引用但不调用 Dispose，旧 store 会被 cell 事件委托继续持有；重建同名 scope 后会再多一份订阅。Shutdown 只遍历仍在字典中的实例，无法释放此前移除的 store。

影响：频繁释放/重建 scope 时事件重复回调并泄漏。当前仓内未见生产调用方，主要影响公共 API 与后续使用。

#### DC-E16｜中｜相同指纹的 Swap 提前返回，跳过 `SchemaVersion` 迁移

位置：[DataCenterHost.cs:206-213](file:///D:/Project/Main/Frame/DataCenter/DataCenter.Hosting/Hosting/DataCenterHost.cs#L206-L213)、[DataCenterHost.cs:470-476](file:///D:/Project/Main/Frame/DataCenter/DataCenter.Hosting/Hosting/DataCenterHost.cs#L470-L476)

提前返回条件没有比较 `plan.SchemaVersion`。正常 `Advance` 路径则会在该字段非空时更新 schema 版本。

影响：指纹相同但计划要求不同 `SchemaVersion` 时，直接复用旧根，不递增代际、不执行迁移，和 `GenerationPlan.SchemaVersion` 的“非空即迁移触发”语义不一致。

#### DC-E17｜中｜兼容适配器的层旁表只按键、不按层

位置：[StorageCellAdapter.cs:22-27](file:///D:/Project/Main/Frame/DataCenter/DataCenter.Core/Compat/StorageCellAdapter.cs#L22-L27)、[StorageCellAdapter.cs:67-105](file:///D:/Project/Main/Frame/DataCenter/DataCenter.Core/Compat/StorageCellAdapter.cs#L67-L105)、[StorageCellAdapter.cs:112-135](file:///D:/Project/Main/Frame/DataCenter/DataCenter.Core/Compat/StorageCellAdapter.cs#L112-L135)

`tierByKey` 是 `key -> tier`。同名键写入不同层后，后写覆盖先写；删除任意一层又直接移除该键登记。删除事件的 Tier 和后续探测可能指向错误层。

影响：按 tier 过滤的事件消费者会误收/漏收；`ClearTier` 也只移除登记，不区分其他层是否仍有同名键。

#### DC-E18｜低/中｜保留键转义可碰撞且不可逆

位置：[StateUriMapper.cs:24-35](file:///D:/Project/Main/Frame/DataCenter/DataCenter.Core/Projection/StateUriMapper.cs#L24-L35)、[StateUriMapper.cs:54-59](file:///D:/Project/Main/Frame/DataCenter/DataCenter.Core/Projection/StateUriMapper.cs#L54-L59)、[StateUriMapper.cs:87-102](file:///D:/Project/Main/Frame/DataCenter/DataCenter.Core/Projection/StateUriMapper.cs#L87-L102)

仅把精确的 `__` 转为 `%5F%5F`，但不转义原本就是 `%5F%5F` 的键，二者生成相同 URI；`TryParseUri` 也不做百分号反转义。

影响：若键字符集允许字面量 `%5F%5F`，两个状态条目会竞争同一图节点，且解析结果不能还原原键。是否构成现实缺陷取决于 StateKey 字符规范。

### 2.3 数据切片与 LoopDecision

#### DC-E19｜高｜提交和回滚都走 `OnTransactionIdle`，回滚后仍可能写提交行

位置：[SliceCaptureObserver.Tx.cs:24-76](file:///D:/Project/Main/Frame/DataCenter/DataCenter.Slice/SliceCaptureObserver.Tx.cs#L24-L76)、宿主通知 [ThreadingSqliteWriteHost.cs:280-305](file:///D:/Project/Main/Frame/CsharpPrj/Operation/DataStoreDriven/Sqlite/ThreadingSqliteWriteHost.cs#L280-L305)、事务结束 [SqliteTransaction.cs:56-85](file:///D:/Project/Main/Frame/CsharpPrj/Plate/DataManage/StorageFramework/Sqlite/SqliteTransaction.cs#L56-L85)

宿主在 `MarkTxIdle` 后异步通知观察者，但通知不含 commit/rollback。观察者在 Idle 时仍执行 Flush、DDL 检查，并在 `TxSeqLo/Hi` 有效时无条件 `AppendCommitRow`。

事务内已执行的账本行与业务行处于同一连接、同一事务；回滚会一并撤销。Idle 后的补写却发生在原生事务已结束之后，可能留下引用已回滚区间的提交行。若回滚前尚未 Flush，Idle 还会在业务旧值上重新生成变更草稿。

影响：业务回滚后切面仍可能出现提交事实、变更记录或 head 推进，破坏账本与业务一致性。需要把事务结束结果传入观察者，或由宿主分别发出 committed/rolled-back 通知；仅靠 idle 无法推断。

说明：正常事务内路径因 `state.TxOpen` 走 DeferCommit，不会在 AfterStatement 中调用 `ExecuteAtomic`。因此“事务内必然再次 `BEGIN IMMEDIATE`”不作为已确认问题收录。

#### DC-E20｜高｜引用补写的源键通常无法命中

位置：[SliceHost.cs:29-45](file:///D:/Project/Main/Frame/DataCenter/DataCenter.Slice/SliceHost.cs#L29-L45)、[SliceCaptureObserver.Tx.cs:103-117](file:///D:/Project/Main/Frame/DataCenter/DataCenter.Slice/SliceCaptureObserver.Tx.cs#L103-L117)、[ThreadingSqliteWriteHost.cs:89-99](file:///D:/Project/Main/Frame/CsharpPrj/Operation/DataStoreDriven/Sqlite/ThreadingSqliteWriteHost.cs#L89-L99)、生产装配 [AgentStorageBundle.cs:315-318](file:///D:/Project/Main/Projects/Plug/Agent/src/Agent.Launcher/Composition/Hosting/Storage/AgentStorageBundle.cs#L315-L318)、[AgentStorageBundle.cs:359-367](file:///D:/Project/Main/Projects/Plug/Agent/src/Agent.Launcher/Composition/Hosting/Storage/AgentStorageBundle.cs#L359-L367)

观察者状态按写 host 规范化后的数据库绝对路径登记；`_primarySourcePath` 却来自 `Scope.json` 的相对路径（当前为 `Data\agent.db`）。`TryFlushRefs` 用原字符串调用 `_sources.TryGetValue`，没有复用 `DbPathOf` 或等价规范化。

影响：`SliceHost.TryFlushRefs()` 返回 false，引用不能在预期边界主动落库；轮末按引用查找区间和计算差值可能失败。若调用方显式传入同一绝对路径或仅在后续事务 Idle 时偶然 flush，则表现会不同。

#### DC-E21｜中｜范围判定只看文件名，`PathPrefix` 被丢弃

位置：[SliceScopeCatalog.cs:30-43](file:///D:/Project/Main/Frame/DataCenter/DataCenter.Slice/SliceScopeCatalog.cs#L30-L43)、[SliceDeclaration.cs:64-83](file:///D:/Project/Main/Frame/DataCenter/DataCenter.Slice/SliceDeclaration.cs#L64-L83)、[SliceDeclaration.cs:106-123](file:///D:/Project/Main/Frame/DataCenter/DataCenter.Slice/SliceDeclaration.cs#L106-L123)

`SourceDto.PathPrefix` 被反序列化后未进入运行期模型；`IsInScope` 只取 `Path.GetFileName` 并返回首个同名声明的 State/Kind。

影响：`Data\Tests`、`Data\Backups` 的目录排除不能按路径生效；不同目录的同名数据库会被错误捕获或漏捕获，首个声明还会决定结果。

#### DC-E22｜中｜Bulk 只写表级 `*` 草稿，真实键的 head 链出现空洞

位置：[SliceCaptureObserver.Flush.cs:77-95](file:///D:/Project/Main/Frame/DataCenter/DataCenter.Slice/SliceCaptureObserver.Flush.cs#L77-L95)、[SliceAppender.cs:39-68](file:///D:/Project/Main/Frame/CsharpPrj/Share/Frameworks/DataSlice/SliceAppender.cs#L39-L68)

超过阈值后，草稿键为 `*`，Appender 只推进 `(table, *)` 的 head；各真实业务键的 head 仍停在 Bulk 前。之后同一真实键发生普通写时，新变更的 `prev_hash` 仍指向旧值。

影响：按单键哈希链回放/校验时，Bulk 区间与后续键级变更接不上，可能误判 Added/Updated 或无法证明连续。需要在 Bulk 区间显式标记“键级链未知/需重建基线”，而不是继续使用旧 head。

#### DC-E23｜中｜LoopDecision 一次 Save 的 8 次独立写没有原子性

位置：[LoopStateStore.cs:58-75](file:///D:/Project/Main/Frame/DataCenter/DataCenter.Extensions.LoopDecision/LoopStateStore.cs#L58-L75)、[LoopStateStore.cs:106-120](file:///D:/Project/Main/Frame/DataCenter/DataCenter.Extensions.LoopDecision/LoopStateStore.cs#L106-L120)

`HasPersisted` 只检查 BudgetLevel；Save 连续写 8 个键，无事务、无版本前置条件。首次写成功后，后续读取就会认为完整状态已持久化。

影响：中途异常会留下混合状态；缺少的 TokenMax 等键被读成 0，可能被解释为额度立即耗尽。订阅者也可能看到中间态。当前仓内未见生产 `.cs` 调用，主要是采用该扩展时的风险。

#### DC-E24｜低/中｜引用队列是全局的，不按源库隔离

位置：[SliceCaptureObserver.Tx.cs:9-10](file:///D:/Project/Main/Frame/DataCenter/DataCenter.Slice/SliceCaptureObserver.Tx.cs#L9-L10)、[SliceCaptureObserver.Tx.cs:108-134](file:///D:/Project/Main/Frame/DataCenter/DataCenter.Slice/SliceCaptureObserver.Tx.cs#L108-L134)

`_refQueue` 不包含 sourceKey；任一源 Flush 都会取出全部待写引用，并写入该源的 `state.Store`。`TryFlushRefs` 还可由边界线程直接使用该源连接。

影响：多库时引用会记错账本，并可能与单写 worker 并发使用同一连接。当前若严格只有一个 in-scope 源，该问题暂不触发。

### 2.4 Standards 读取、遍历与一致性判据

#### DC-E25｜高｜缺少 `rows/items` 时读取器无限递归

位置：[StandardJson.Impl.Scripted.cs:897-920](file:///D:/Project/Main/Frame/DataCenter/DataCenter.Standards/StandardJson.Impl.Scripted.cs#L897-L920)；调用入口：[StandardJson.Impl.Scripted.cs:732-763](file:///D:/Project/Main/Frame/DataCenter/DataCenter.Standards/StandardJson.Impl.Scripted.cs#L732-L763)

`from:"table"` 且没有 `rows` 时，`RowSource` 用同一个 `owner` 再次 `ReadArg`；`from` 仍为 `table`，于是再次进入 `RowSource`。`presence/items` 同理。原实现中用于抛错的引用比较因 `JsonElement` 是值类型而从未可达，迁移时刻意保留了旧行为。

影响：直接读取、关闭结构门校验，或结构门收集违规后仍尝试 Load 以汇总语义错误时，都可能栈溢出而不是得到 `StandardViolationException`。

#### DC-E26｜高｜混合形态的 `all/any` 可同时解析，运行期只执行其中一个

位置：[StandardJson.Impl.Scripted.cs:979-1009](file:///D:/Project/Main/Frame/DataCenter/DataCenter.Standards/StandardJson.Impl.Scripted.cs#L979-L1009)、[StandardJson.Impl.Scripted.cs:1028-1042](file:///D:/Project/Main/Frame/DataCenter/DataCenter.Standards/StandardJson.Impl.Scripted.cs#L1028-L1042)、求值顺序：[ScriptedExprEvaluator.cs:45-60](file:///D:/Project/Main/Frame/CsharpPrj/Strategy/Observability/Ports/Eval/Expr/ScriptedExprEvaluator.cs#L45-L60)

当前只拒绝“两个都是对象”或“两个都是数组”。例如 `all` 为数组、`any` 为对象时，会同时写入 `AllOf` 与 `Any`；求值器先命中 `Any`，后面的 `AllOf` 被静默忽略。反向混合亦然。

影响：声明中的一部分条件不参与布尔结果，装载期也没有报错。C10 注释明确说明“算子组恰一”尚未接入。

#### DC-E27｜中｜`list/map` 简写被解析，却不被识别为已有 Source

位置：[StandardJson.Impl.Scripted.cs:736-763](file:///D:/Project/Main/Frame/DataCenter/DataCenter.Standards/StandardJson.Impl.Scripted.cs#L736-L763)、[StandardJson.Impl.Scripted.cs:958-965](file:///D:/Project/Main/Frame/DataCenter/DataCenter.Standards/StandardJson.Impl.Scripted.cs#L958-L965)

前面的简写归一化支持 `list` 和 `map`，`HasSource` 却只列出 `table/presence` 等，漏掉二者。结果是 `Source=null`，虽然 `ListItems/Pairs` 已解析，但表达式运行期无法取得该源。

影响：形如 `{"list":{"items":[...]}}`、`{"map":{"pairs":[...]}}` 的声明可能装载成功，到求值时才报“未声明来源或算子”。

#### DC-E28｜高/中｜场景 `project` 脱离语义遍历，C13 也只查顶层投影

位置：[StandardNodeWalk.cs:292-300](file:///D:/Project/Main/Frame/DataCenter/DataCenter.Standards/StandardNodeWalk.cs#L292-L300)、[StandardImplConsistency.cs:216-230](file:///D:/Project/Main/Frame/DataCenter/DataCenter.Standards/StandardImplConsistency.cs#L216-L230)、模型：[DeliverStandard.cs:51-66](file:///D:/Project/Main/Frame/DataCenter/DataCenter.Protocol/Standards/DeliverStandard.cs#L51-L66)

`ScenarioBodyStandard.Project` 已建模并读取，但 `ScenarioChildren` 只展开 binds、deps、script、scopes、deliver；C13 也只检查 `impl.Project` 和 `impl.ScriptProject`，没有遍历各场景的 `body.Project`。

影响：场景投影内的非法字段、越界 `dep`、未声明作用域等绕过 C8/C9/C11/C13；运行期执行场景投影时才失败。

#### DC-E29｜中｜C9 漏掉负下标、空调用和 `other` 引用

位置：[StandardImplConsistency.cs:91-117](file:///D:/Project/Main/Frame/DataCenter/DataCenter.Standards/StandardImplConsistency.cs#L91-L117)

依赖参数只检查 `depIndex >= i`，不检查 `<0`；投影依赖只检查 `projectDep >= deps.Count`，同样不检查负数。`call` 非空时才检查是否存在，空 call 被跳过；`countEqual` 使用的 `other` 没有引用完整性校验。

影响：负数索引、缺失调用或错误比较引用可通过装载校验，由运行期抛错或产生未定义结果。

#### DC-E30｜中｜C11 合并所有场景的作用域名，场景之间可互相放行

位置：[StandardImplConsistency.cs:166-175](file:///D:/Project/Main/Frame/DataCenter/DataCenter.Standards/StandardImplConsistency.cs#L166-L175)、[StandardImplConsistency.cs:255-260](file:///D:/Project/Main/Frame/DataCenter/DataCenter.Standards/StandardImplConsistency.cs#L255-L260)

`CollectScopeNames` 将端口级和全部场景级 `scopes[].as` 放进同一个集合，随后检查所有 ValueSource。

影响：甲场景声明的临时目录名可让乙场景中的同名引用通过；诊断也无法指出正确的场景归属。

#### DC-E31｜中｜C1 漏扫 products，且重复键可能在 C1 汇总前直接抛 BCL 异常

位置：[StandardConsistency.cs:62-73](file:///D:/Project/Main/Frame/DataCenter/DataCenter.Standards/StandardConsistency.cs#L62-L73)、[StandardConsistency.cs:139-145](file:///D:/Project/Main/Frame/DataCenter/DataCenter.Standards/StandardConsistency.cs#L139-L145)、[StandardCatalog.cs:32-45](file:///D:/Project/Main/Frame/DataCenter/DataCenter.Standards/StandardCatalog.cs#L32-L45)

原始 JSON 扫描只有 ports、events、fakes，没有已装载的 ProductsJson；重复端口/产品键还会在构造目录索引时由 `ToDictionary` 先抛异常。

影响：产品台账的重复 JSON 键可能被 `JsonDocument` 合并而不报 C1；其他台账的重复键也可能无法按设计汇总成完整 `StandardViolationException`。

#### DC-E32｜中｜通用 StandardReader 会把错误类型静默改成 null/default

位置：[StandardReader.cs:155-205](file:///D:/Project/Main/Frame/DataCenter/DataCenter.Standards/StandardReader.cs#L155-L205)

非数组子节点、非对象 map、错误的 string/bool/int 都返回 null 或默认值；字符串数组中的非字符串项被过滤。

影响：绕过结构门直接 `Load`，或 `validateSchema=false` 时，非法声明会被改写成缺省模型，后续语义检查可能基于缺失数据产生漏报。默认 `LoadValidated` 且结构门有效时，该问题主要是降级路径风险。

#### DC-E33｜中｜C12 接受“仅 wrap、无 contract”，与运行期要求不一致

位置：[StandardImplConsistency.cs:192-206](file:///D:/Project/Main/Frame/DataCenter/DataCenter.Standards/StandardImplConsistency.cs#L192-L206)

判据认为 `Contract is not null || Wrap is not null` 即可。运行期组合依赖构建对 wrap 仍要求 contract（相邻基础库 `ComposedDeps`）。

影响：语义校验通过的声明在装配或执行期才失败。需要统一“wrap 是否可独立使用”的真实契约；若运行期已放宽，则应删除多余检查而不是继续保留两套口径。

#### DC-E34｜低/中｜schema 枚举同步器会把未解决项计入 changes，并丢弃非法枚举项

位置：[SchemaEnumSynchronizer.cs:189-204](file:///D:/Project/Main/Frame/DataCenter/DataCenter.Standards/SchemaEnumSynchronizer.cs#L189-L204)、[SchemaEnumSynchronizer.cs:217-224](file:///D:/Project/Main/Frame/DataCenter/DataCenter.Standards/SchemaEnumSynchronizer.cs#L217-L224)、[SchemaEnumSynchronizer.cs:389-401](file:///D:/Project/Main/Frame/DataCenter/DataCenter.Standards/SchemaEnumSynchronizer.cs#L389-L401)

“未找到节点/无法解析（跳过）”也加入 `changes`；读取 enum 时过滤掉非字符串项。

影响：工具可能把未修复漂移当作已处理变更并返回成功；非法额外 enum 值不参与对账。该问题影响维护工具，不直接影响运行期状态。

## 3. 重复逻辑与冗余逻辑

### DC-R01｜状态读写的双载体不是可长期保留的等价兼容

证据：[StateCenter.cs:97-121](file:///D:/Project/Main/Frame/DataCenter/DataCenter.Core/Core/StateCenter.cs#L97-L121)、[StateCenterEntrySource.cs:31-41](file:///D:/Project/Main/Frame/DataCenter/DataCenter.Core/Projection/StateCenterEntrySource.cs#L31-L41)

根键 `ns:scope:key` 与 scope 子单元裸键承担同一逻辑状态域，却互不可见。这里的“双真源”不是单纯多一层包装，而是 DC-E12 的根因。应收敛写入路径或统一键/载体投影规则；在统一前，不能简单删除其中一个枚举源。

### DC-R02｜图端点与字段闭合规则至少有三套实现

证据：[DeclarativeGraphComposer.cs:347-384](file:///D:/Project/Main/Frame/DataCenter/DataCenter.Core/Dataflow/DeclarativeGraphComposer.cs#L347-L384)、[LineageProjector.cs:96-125](file:///D:/Project/Main/Frame/DataCenter/DataCenter.Core/Dataflow/LineageProjector.cs#L96-L125)、[ProvenanceStore.cs:38-47](file:///D:/Project/Main/Frame/DataCenter/DataCenter.Core/Dataflow/ProvenanceStore.cs#L38-L47)

Composer 校验产品和目标字段，Projector 再实现一遍，ProvenanceStore 又缺失应有校验。规则相同但处置分别是诊断、抛异常和不检查，已经造成 DC-E08。适合抽成唯一的边闭合判定，由各入口选择“诊断/抛错”的表现形式。

### DC-R03｜数据边族判断重复

证据：[DataflowEdgeSet.cs:35-37](file:///D:/Project/Main/Frame/DataCenter/DataCenter.Core/Dataflow/DataflowEdgeSet.cs#L35-L37)、[DeclarativeGraphComposer.cs:396-398](file:///D:/Project/Main/Frame/DataCenter/DataCenter.Core/Dataflow/DeclarativeGraphComposer.cs#L396-L398)、[LineageProjector.cs:102-104](file:///D:/Project/Main/Frame/DataCenter/DataCenter.Core/Dataflow/LineageProjector.cs#L102-L104)

`derives/aggregates` 的 Ordinal 判断至少复制三份。新增数据边族时容易只改其中一处。应使用 `DataEdgeKinds` 上的单一分类函数。

### DC-R04｜边 ID 存在两种不同拼接语法

证据：[DeclarativeGraphComposer.cs:246-259](file:///D:/Project/Main/Frame/DataCenter/DataCenter.Core/Dataflow/DeclarativeGraphComposer.cs#L246-L259)、[EdgeProductSpec.cs:82-93](file:///D:/Project/Main/Frame/DataCenter/DataCenter.Protocol/Dataflow/EdgeProductSpec.cs#L82-L93)

Composer 使用 `from|kind|to[|label]`；`EdgeProductSpec` 使用 `from|label|to`。边同时作为产品和关系存在时，两套 ID 无法直接对应，跨产品/数据边关联需要额外映射。若二者用途不同，应在命名和转换函数中明确，而不是都称为“规范边 ID”。

### DC-R05｜`DependsOn` 与边声明形成双事实源

证据：[DeclarativeGraphComposer.cs:161-172](file:///D:/Project/Main/Frame/DataCenter/DataCenter.Core/Dataflow/DeclarativeGraphComposer.cs#L161-L172)、[DeclaredGraphFingerprint.cs:56-60](file:///D:/Project/Main/Frame/DataCenter/DataCenter.Core/Dataflow/DeclaredGraphFingerprint.cs#L56-L60)、[RecomputePlanner.cs:41-53](file:///D:/Project/Main/Frame/DataCenter/DataCenter.Core/Dataflow/RecomputePlanner.cs#L41-L53)

`product.DependsOn` 被复制进产品并纳入指纹，但重算遍历只使用边。只改 `DependsOn` 会改变声明版本，却不改变影响面；它与边表达的依赖是否等价、是否必须一致，没有统一判据。应明确唯一权威，另一形式若保留则只作为派生投影并做一致性校验。

### DC-R06｜Standards 有两套手工下钻树，已经发生口径分叉

证据：[StandardNodeWalk.cs:244-300](file:///D:/Project/Main/Frame/DataCenter/DataCenter.Standards/StandardNodeWalk.cs#L244-L300)、[StandardPortRelations.cs:109-202](file:///D:/Project/Main/Frame/DataCenter/DataCenter.Standards/StandardPortRelations.cs#L109-L202)

一套服务 C8/C11 等值源遍历，另一套服务类型/成员关系收集；两者分别手写 Step、Construct、Invoke、ValueSource 的展开。场景 `Project` 漏遍历说明新增模型成员时两套树没有同步。`ExprStandard.Walk` 与 `ExprLayout` 已提供部分单源机制，可考虑让关系收集复用同一子槽投影。

### DC-R07｜`concat` 被完整解析两遍

证据：[StandardJson.Impl.Scripted.cs:1011-1012](file:///D:/Project/Main/Frame/DataCenter/DataCenter.Standards/StandardJson.Impl.Scripted.cs#L1011-L1012)、[StandardJson.Impl.Scripted.cs:1119-1148](file:///D:/Project/Main/Frame/DataCenter/DataCenter.Standards/StandardJson.Impl.Scripted.cs#L1119-L1148)

每个 `concat` 先经 `ExprList` 解析为普通表达式，再由 `ReadConcatParts` 解析一遍以识别条件段；没有条件段时第二份结果被丢弃。嵌套 concat 会重复递归，深度较大时产生明显额外分配和解析量。应在一次遍历中同时得到普通段或条件段。

### DC-R08｜同一 ports JSON 每次装载重复整文解析，切片列清单也未单源化

证据：[StandardCatalog.cs:79-93](file:///D:/Project/Main/Frame/DataCenter/DataCenter.Standards/StandardCatalog.cs#L79-L93)、[StandardJson.cs:83-128](file:///D:/Project/Main/Frame/DataCenter/DataCenter.Standards/StandardJson.cs#L83-L128)；切片读取：[SqlSliceStore.Read.cs:23-71](file:///D:/Project/Main/Frame/DataCenter/DataCenter.Slice/SqlSliceStore.Read.cs#L23-L71)、[SliceSchema.cs](file:///D:/Project/Main/Frame/DataCenter/DataCenter.Slice/SliceSchema.cs)

- `ReadPorts` 与 `ReadData` 各自 ParseRoot、闭合键并枚举同一文档；可一次解析根节点后分派两个段。
- 切片变更查询的列清单在多个 SELECT 中重复，而 schema 中的 `ChangeColumns` 未成为 SQL 的唯一来源。新增列时容易只改建表或部分查询。

### DC-R09｜若干公共/内部能力在仓内未见生产调用，删除前需确认扩展契约

以下成员在全仓 `.cs` 搜索中未见生产调用，部分仅有测试或定义处自引用：

- `IterationIdempotencyKeys.Compute`：[IterationIdempotencyKeys.cs:12](file:///D:/Project/Main/Frame/DataCenter/DataCenter.Extensions.Iteration/IterationIdempotencyKeys.cs#L12)
- `IterationReadModels.RegisterAll`：[IterationReadModels.cs:57](file:///D:/Project/Main/Frame/DataCenter/DataCenter.Extensions.Iteration/IterationReadModels.cs#L57)
- `IterationProductCatalog.OutFieldNames`：[IterationProductCatalog.cs:138](file:///D:/Project/Main/Frame/DataCenter/DataCenter.Extensions.Iteration/IterationProductCatalog.cs#L138)
- `SliceSandbox.MaterializeToTemp/Diff`：[SliceSandbox.cs:74](file:///D:/Project/Main/Frame/DataCenter/DataCenter.Slice/SliceSandbox.cs#L74)
- `ISliceSpanSource.GetChangesBySpan`：[SliceSpan.cs:14](file:///D:/Project/Main/Frame/DataCenter/DataCenter.Slice/SliceSpan.cs#L14)
- `SqlSliceStore.RemoveRowKey`：[SqlSliceStore.Write.cs:196-202](file:///D:/Project/Main/Frame/DataCenter/DataCenter.Slice/SqlSliceStore.Write.cs#L196-L202)

它们可能是公共 API、测试辅助或仓外消费点，不能仅凭当前仓库搜索直接判定死代码。建议先标注“兼容/外部扩展/实验能力”，再决定保留、测试覆盖或删除。

## 4. 需要外部约定确认的风险

1. **跨代槽对象所有权**：[OrderedRuntimeSlotPartition.cs:49-60](file:///D:/Project/Main/Frame/DataCenter/DataCenter.Core/Roots/OrderedRuntimeSlotPartition.cs#L49-L60)、[OrderedRuntimeSlotPartition.cs:106-117](file:///D:/Project/Main/Frame/DataCenter/DataCenter.Core/Roots/OrderedRuntimeSlotPartition.cs#L106-L117) 覆盖旧实例时不 Dispose。若旧槽实现 `IDisposable` 且无其他所有者，可能泄漏；需确认工厂和根释放的所有权约定。
2. **URI 字符集**：DC-E18 是否能由合法键触发，取决于 `StateKey` 是否允许字面量 `%5F%5F`、`/`、`:` 等字符。当前映射没有完整 URL 转义，建议先明确允许字符集。
3. **多进程/多 host 的提交序号**：[SqlSliceStore.Write.cs:103-122](file:///D:/Project/Main/Frame/DataCenter/DataCenter.Slice/SqlSliceStore.Write.cs#L103-L122) 使用 UPDATE 后 SELECT，未在同一原子事务内完成。单进程单写 worker 下安全；多进程同库时可能读到他人推进后的值，需确认部署约束。
4. **幂等键拼接碰撞**：[IterationIdempotencyKeys.cs:20-40](file:///D:/Project/Main/Frame/DataCenter/DataCenter.Extensions.Iteration/IterationIdempotencyKeys.cs#L20-L40) 使用未转义的 `|`。若键分量可包含该字符，不同元组可能生成同一键；需要输入字符规范或长度前缀编码。
5. **JSON 非有限浮点**：[JsonValueCodec.cs:20-28](file:///D:/Project/Main/Frame/DataCenter/DataCenter.Core/Projection/JsonValueCodec.cs#L20-L28) 可能原样输出 `NaN/Infinity`。下游若要求严格 JSON，会解析失败；若明确允许非标准浮点则无问题。
6. **`crossCutting` 声明被接受但不进入模型**：[StandardJson.cs:120-127](file:///D:/Project/Main/Frame/DataCenter/DataCenter.Standards/StandardJson.cs#L120-L127) 附近未读取该字段，`DataStandardItem` 也无对应成员。需确认它是历史标记还是仍有原始 JSON 消费者；若后者存在，则信息已在规范化时丢失。
7. **仓外 Store/生命周期实现**：本次未审计仓外 `IGraphStore`、`IProvenanceStore`、槽工厂和 `IStateInitializer` 实现。不能根据仓内没有调用就判定这些接口或兼容适配无用。

## 5. 已核查但未作为缺陷报告的事项

- **Compat 适配层不能整体删除**：`StorageCellAdapter`、`DataCellStorageView`、`StorageCellPartitionFactory` 等仍有实际生产调用；当前问题是局部语义不一致，而非整层死代码。
- **正常 SQLite 事务内不会仅因 `ExecuteAtomic` 必然嵌套开启事务**：事务中的 AppendDrafts 走 DeferCommit 分支。真正高风险是 DC-E19 的提交/回滚不可区分。
- **声明边与观测边同时投影本身不是重复缺陷**：保留两类证据符合现有设计；问题在于查询边被错误写成 observed、同 ID 覆盖以及重复归属边的来源未统一。
- **Kahn 拓扑对平行边的入度处理、Ancestors 反向遍历**：静态核查未见确定性错误。
- **SQL 注入**：切片动态表名/列名有标识符校验，值使用参数；未发现可证实的注入路径。
- **`IStateInitializer` 等扩展接口**：仓内调用少不等于仓外无用，未列入确定冗余。

## 6. 建议的处理顺序

1. **先修数据正确性和假账**：DC-E19、DC-E20、DC-E12、DC-E01、DC-E14。
2. **再修“校验全绿但运行失败/结果失真”**：DC-E25 至 DC-E33、DC-E06 至 DC-E10、DC-E22。
3. **统一单源规则**：状态载体与键映射、图端点闭合/边 ID/边分类、Standards 子节点遍历、声明漂移比较。
4. **最后清理低调用 API 和重复解析**：先确认公共扩展契约，避免为减少行数删除外部能力。

修复后的验证应优先使用最小判别用例：回滚不得产生提交行、相对/绝对路径引用必须命中、scope 裸键必须可枚举、连续同参数读模型只能投影一次、字段 `a->c;b->d` 不得出现四条链、混合 `all/any` 必须在装载期失败。上述用例本次均未执行。

## 7. 2026-12-05 实施记录（第二轮）

### 7.1 已落盘的重构

- **图线**：新增 `GraphRules` 统一边分类、端点闭合、字段配对和形状比较；新增 `DataEdgeIds` 兼容两类历史 ID。字段重算按实际端点选根并覆盖孤立已登记字段；Q1 支持深度限制和不可达环检测；Q3 同序配对；Diff/指纹覆盖完整字段、迁移和边；新增 `GraphSnapshotHistory` 并由宿主跨代持有；查询不再写 observed，Q6 排除查询审计；投影遵守 Scope；历史观测边遇到已删除产品时不再使全部查询失败；`ProvenanceStore.AttachSchema` 支持跨代更新。
- **状态线**：`StateCenterEntrySource` 统一枚举根全键、scope 完整键和裸键，按“根全键 > scope 完整键 > scope 裸键”处理同 URI 竞争；`ReleaseScope` 退订并释放 Store；缓存使用稳定参数键，string/值类型 owner 按值共享，null TTL 保持“不按时间过期”；写门只负责落库、版本分配和入队，最外层统一 FIFO 排空，避免同步重入造成事件倒序；同指纹但 SchemaVersion 不同的 Swap 不再提前返回；适配器旁表按 `(key,tier)` 区分；URI 对 `%` 编码并对键段可逆解码。
- **Standards 线**：缺 `rows/items` 改为显式违规，不再自递归；混合布尔算子被拒绝；`list/map` 纳入 Source；`concat` 不再重复完整解析；场景 `project`、`step.Source`、`save.set`、`dep.calls[].value`、`json.text/options`、`throw` 等进入统一遍历；C9 检查负下标/空引用/other，C11 按场景隔离作用域，C1 覆盖 products 和重复索引键，C12 与运行期 contract 要求对齐；读取器不再把错误类型静默改成默认值；schema 同步的未解决项不再计为成功变更。
- **切片与决策线**：事务结果通知区分 Committed/RolledBack；回滚清理 pending、引用、RowKeys 和 DDL 摘要，不写提交行；提交成功后才补提交事实；路径经统一规范化并支持相对声明，引用队列按源隔离；`PathPrefix` 进入模型并按最具体完整路径匹配；Bulk 后真实键首次写强制重建基线；读取列复用 `SliceSchema.ChangeColumns`，修复 INTEGER `ordinal` 读取；Loop 增加可注入的八项批量写端口，同时保留原八键格式和兼容构造。
- **回归用例**：在 `DataCenter.Tests` 增补状态、图、Standards、Slice/Loop 相关测试。Standards/Slice 因原工程未直接引用对应程序集，采用反射加载权威产物；尚未运行。

### 7.2 部分完成与明确限制

1. **DC-E12 / DC-R01 仅完成读面统一，未合并写 API**：根全键与 scope 子单元仍是两种物理写入口。当前投影不再丢裸键，但“跨 API 不互通”的写语义仍存在；彻底合并需要单独确认 `BeginTransaction(scope)` 的隔离与迁移兼容。
2. **DC-E23 未获得生产级原子批量后端**：`ILoopStateBatchWriter` 可接入八项事务，但默认 `LoopStateStore.Save` 仍是八次独立写。已放弃会产生第二状态真源的单 JSON 快照方案。
3. **DC-E19 对新 SQLite host 已精确修复**：旧 host 只有 Idle 时，能根据本事务 `slice_change` 是否仍存在判断结果；空事务且有 pending/ref、或探测失败时会挂起源捕获并报告，而不是猜测提交/回滚。
4. **DC-E18 只解决键段碰撞与可逆解码**：domain、scope 中的 `/`、`:` 尚未做完整 URI 编码；完整字符集仍需外部规范。
5. **DC-E13 的 FIFO 保证覆盖 `StateCenter`、`StateTransaction` 和经 `StateSubscriptionHub.Publish` 的发布者**：直接绕过 hub 的存储写不在顺序门内；异步 dispatcher 仍须遵守既有“按调用顺序串行派发”契约。
6. **跨代快照是宿主实例内的内存历史**：不跨进程持久化；自定义 `IGraphQuery` 或自定义 `IProvenanceStore` 需自行接入对应生命周期。
7. **DC-R09 的低调用公共 API 全部保留**，未凭仓内搜索直接删除。

### 7.3 验证状态

- 已做：代码复查、调用点交叉核对、IDE 诊断（返回 0 条）、限定路径 `git diff --check`（通过）。
- **未做：编译、测试、运行程序、SQLite 故障注入、并发复现。** 因此本文中的“已修复”均指代码已实施，不代表测试已通过。
- 待验证的优先顺序：重建相邻 CsharpPrj 权威产物 → 构建 DataCenter → 运行 DataCenter.Standards.Tests 与 DataCenter.Tests 中新增回归及相关既有测试 → 再决定是否处理存量 JSON 的新增严格校验失败。
- 未执行 git commit、push 或任何写 git 操作。

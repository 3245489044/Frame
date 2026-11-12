# HSM 内核（Modules.StateMachine.Hierarchy）

零依赖层级状态机内核（BasicMethod 层），供 Frame/Agent 复用。

## 结构

| 文件 | 职责 |
|---|---|
| `StateMachinePrimitives.cs` | `StateId` / `StateEvent` / `StateNode` / `TransitionDefinition` / `RegionDefinition` |
| `StateMachineDefinition.cs` | 不可变定义（路径/初始叶子查询） |
| `StateMachineDefinitionBuilder.cs` | C# 构建器（Build 内校验） |
| `StateMachineDefinitionValidator*.cs` | 8 类定义校验 + 可达性 |
| `StateSnapshot.cs` | root→leaf 路径 + 区域 + 历史 + 序列 |
| `StateMachineRuntime*.cs` | 串行事件、叶→根候选、LCA 进出、历史、区域、完成转移 |
| `Adapters/RegionAdapters.cs` | 平面机/委托/边表 → 区域适配器 |

## 语义

- 外部只能 `SendAsync`；动作内再 `Send` 入队（不重入）。
- 候选选择：深度大 → `Priority` 大 → 声明序；定义期同键同优先级冲突判红。
- 退出：叶→LCA；进入：LCA→叶；正交区域按声明序。
- 内部转移（`Internal=true`）只执行 Action，不触发 OnEntry/OnExit。
- `HistoryMode`：`Shallow` 恢复直接子态；`Deep` 恢复完整叶子路径。
- 子机终态 → `OnTerminal` 回调（父机可接 `completed`）。
- 动作异常：记录 `LastError` 并抛出，禁止静默吞。

## 宿主集成

`Share.StateManagement.Hierarchy.HierarchicalStateMachineHost`：

- 存储键 `StateKey("statemachine", scope, machineId)`。
- 转移后落 `IStateStore` 并经 `StateSubscriptionHub` 发布（版本 = `Sequence`）。
- 快照缺失 ⇒ 从定义初始态开始，不伪造中间态。

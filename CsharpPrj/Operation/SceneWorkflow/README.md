# SceneWorkflow（C# 编排位）

本目录是「以 `Operation\WorkFlowMethod` 为编排基座」的**落位点**。当前只有一份声明面：

- `SceneChain.spec.json` —— 单件闭环的节点表、端口表与不变量。它是 PS 动作面（`PowerShellScript\Scene\Invoke-Scene.ps1`）与未来 `NodeProcess` 宿主之间的**单一契约**：端口名、节点 id、失败策略在这里定，两侧不得各自再写一份。

## 为什么这里还没有 Host 工程（事实，不是省略）

要让 `NodeProcess` 管线真正跑起来，需要解决的问题不是「写不写代码」，而是**装配前提**。以下是本仓实测得到的事实：

1. `NodeProcessPipelineBuilder` 的 stage 序是封闭的（`AddGraphDefinition → AddNodeChain → AddNodeExtractor → AddGraphChainUpdate → AddNodeExecution → AddNodeLoop → AddNodeMetrics`，且 `AddNodeOutputStore` 必须挂在 `AddNodeLoop` 之前）。其中 `AddGraphDefinition` 要求 `GraphFoundation.Abstractions.IGraph<string, NodeConfig, object>` 与可选 `SessionFactory`——这需要 GraphFoundation 的会话装配，不能只 new 一个空图。
2. 本仓**没有任何 `NodeProcessPipelineBuilder` 的既有调用方**（全仓 `*.cs` 搜索为 0 命中），因此没有可照抄的装配样板；`FrameworkInitializer` 在仓内也不存在，`UnifiedRegistryCenter` 的初始化链由消费方外部负责。
3. `WorkflowMethodExecutionService` 需要 `IFunctionHub` + `IStepExecutor` + `IFunctionExecutor` 三个具体实现才能构造，它跑的是 RGE 路径（`WorkflowDefinitionEntry`），与 NodeProcess 的端口物化/单写门不是同一条。

在这三条前提没有解法之前，写一个「看起来能跑」的 Host 只会制造第二个实现，并且无法被验证——这违背本仓「禁静默失败、单一实现」的纪律。因此 v1 的执行路径是：

```
Agent / 脚本  →  Invoke-Frame.ps1 -Action scene-*
                    └─ Invoke-Scene.ps1（动作面，只转发）
                          └─ SceneBake/build/cli.js（唯一实现）
```

## 下一步（Host 落地时要做的三件事，顺序不可换）

1. **先解决 GraphFoundation 会话装配**：找到仓库里已有的 `IGraph<string, NodeConfig, object>` 构造路径（`GraphFoundation.Models` 下的 `Graph<>` 或 `GraphFramework` 的快照加载），写出一个最小可编译的 `AddGraphDefinition` 调用样例，并确认它能在无 UI、无 DI 容器的情况下跑通。
2. **再实现执行器**：`INodeExecutor.ExecuteAsync(NodeConfig, WorkflowExecutionContext) → NodeExecutionResult`，每个节点是把 `spec.json` 的 `action` 与 `parameterKeys` 翻成一次 `Invoke-Frame.ps1 -Action scene-*` 调用；端口值只取 path/hash/count。失败的 `NodeExecutionResult.Success=false` 必须带稳定 code（与 `check.json` 的 code 同一套）。
3. **最后接输出存储与单写门**：`INodeOutputStore.WriteOutputAsync(workflowId, nodeKey, port, value, visibility, executionId)` 由 `NodePersistCoordinator` 独占写；`_stepSelector` 从 `plan` 或 `bake` 续跑要能命中——这正是「改材质不重跑几何」的落地方式。

在 1 完成之前，任何 Host 代码都只能停在「抄 DTO」，没有验证价值。

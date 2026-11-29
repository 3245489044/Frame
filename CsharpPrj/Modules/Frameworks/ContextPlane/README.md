# ContextPlane — 上下文面通用框架（Modules / L1）

> 四个问题统一由本框架回答：上下文怎么划分（六轴 + ContextId）、字段怎么分类（DataClassManifest）、跨节点怎么传（ContextCapsuleV1 + 五条准入）、提示词怎么构建（PromptPlan 固定块序 + 预算 + 哈希）。
> 纯函数内核：零 LLM、零 IO、零执行体；物理存储经端口由宿主实现。

## 结构

```text
Contracts\      ContextAxes / ContextId / DataClassManifest / ContextCapsuleV1 / PromptPlanV1
Partition\      ContextPartitioner（ContextId 单 owner）
Classification\ FieldClassifier（默认 ToolRaw，deny-by-default）
Transfer\       CapsuleAssembler / CapsuleAdmission（五条）/ CapsuleLineage / CapsuleCompactor
Prompting\      PromptPlanner（纯函数）/ PromptRenderer（system/l1/l2）
Projection\     ContextProjection（只读投影）
Ports\          ICapsuleSink / ICapsuleSource / IReferenceResolver / IReceiptSource / IClock
Declarations\   data-classes-v1 / stage-policy-v1 / block-budget-v1（嵌入资源，唯一声明面）
```

## 铁律（ModuleRule，违反即判红）

1. **BCL-only 内核**：不引用 `Share.*/Strategy.*/Operation.*/Agent.*` 与任何 UI 类型；零 ProjectReference。
2. **零执行体**：不调 LLM、不写库、不读文件；写读胶囊经端口。
3. **零域词**：内核不出现 `cline/agent/workflow`；stage 为不透明令牌，合法转移由 `stage-policy-v1` 声明。
4. **默认拒绝**：未命中分类规则 = `ToolRaw`（`promptEligible=false`）。
5. **丢弃可见**：被排除项必须进 `drops[]`（`reason` 非空）。
6. **单源**：分区登记 / 分类装载 / 准入 / 提示词计划各只有一个定义点。

## 门禁

`ContextPartitionSingle` · `DataClassComplete` · `NoTransientInPrompt` · `CapsuleAdmission` · `CapsuleRefsResolvable` · `PromptPlanDeterministic` · `PromptBudget` · `TransferLineage` · `DropVisible` · `FullHistoryAuthorized`（`Environment\CentralTest\Tools\Gate\Spec\ContextPlane.*.gate.psd1`）。
测试：`Modules.Tests\ContextPlane.Tests`（`-Test ctxplane`）。

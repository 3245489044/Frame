# Feature — 顶层功能维护框架（Modules / L1）

> 以「功能（Feature）」为原语的通用框架，与 `Pipeline`（时间轴）、`CircuitFramework`（拓扑轴）**并列**，互不引用。
> 唯一执行内核仍是 `BasicMethod.Block`；本框架的提交循环是**单事务顺序 fold**，不是执行框架。

## 结构

```text
Contracts\   FeatureSpec / FeatureFacet / FeatureOp / FeatureDocument / FeatureCodes / FeatureFormat / FeatureTarget
Ports\       IFeatureFactsSource / IFeatureDeclarationSource / ISelectionSource / IFeatureOpHandler / FeatureOpResult
Kernel\      FeatureComposer(.Order/.Validate) / FeatureParser(+Lines/Validate) / FeatureDiffer / FeatureValidator / FeatureProjector
Runtime\     FeatureSession / FeatureWriter(+Receipt) / FeatureOpHandlerRegistry(+/Ledger) / FeatureEntry / FeatureCatalog
Declarations\ FeatureDeclaration(Block/Facet/Option) / FeatureDeclarationCatalog（schema 哨兵 feature-v1）
```

## 铁律（ModuleRule，违反即判红）

1. **BCL-only 内核**：不引用 `Share.*`/`Strategy.*`/`Operation.*`/任何 UI 类型；唯一工程引用 = `Modules.Data.NodeText`（摘要单源）。
2. **零域词**：内核不出现 `prompt/task/history/round/node/slot/window`；实体只经不透明 `FeatureSubject(Kind, Identity)` 与 `FeatureTarget(domain:key#field)`。
3. **六步单实现**：`Compose / Parse / Diff / Validate / Project / ApplyAsync` 各只有一个定义点。
4. **单事务**：`FeatureWriter.ApplyAsync` 是唯一写入口；失败必须给 `Completed/Pending/Faults`，禁部分成功报成功；无重试/超时/分支（出现即红）。
5. **并列不派生**：本工程不引用 `Proj_Pipeline`；`Pipeline` 不引用本工程；组合只在 Handler（上层）。
6. **摘要单源**：文档 `Digest` 委托 `Share.Composition.Text.TextDigest.Hash`（legacy 命名空间，程序集在 Modules）。

## 生命周期（单向）

```text
Fact ──Compose──▶ Document ──(编辑)──▶ 草稿
                                  ├─ Parse    → 结构 fault（保留草稿）
                                  ├─ Validate → digest/provider/键/基数 fault
                                  ├─ Diff     → Plan（0 op ⇒ 不写）
                                  ├─ Apply    → Receipt（ok / partial / rejected）
                                  └─ Project  → Cell[]（只读，零写）
```

## 门禁

- `FeatureContract`：六步定义点各 1 / 不引用 `Proj_Pipeline` / 旧命名空间=0（`Environment\CentralTest\Tools\Gate\Spec`）。
- `FeatureSingleCompose` / `FeatureSingleWriter` / `FeatureFrameDomainLeak` / `FeatureDeclarationSentinel`：单实现 + 零域词 + 哨兵单源。
- 测试：`Modules.Tests\Feature.Tests`（`-Test feature`，13 例：契约/确定性/单事务三态/声明哨兵/目录）。

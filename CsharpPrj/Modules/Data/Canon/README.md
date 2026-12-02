# Canon — 数据分类与绑定内核

> 通用框架（`Modules/Data/Canon`，程序集 `Modules.Canon`）。**以数据为核心**：先把「层 / 实体类型 / 关系类型」收成唯一 canon，再在此基础上做绑定、导航与 UI 投影。

## 1. 职责边界

| 属于本内核 | 不属于本内核 |
|---|---|
| 层集与层树（根/父/归属边/呈现序） | 具体层名（`history/task/node` 等） |
| 实体类型分类 facet 的**必填校验** | 声明文件的解析（生成器负责） |
| 关系类型（Class + 端点 + 图策略）校验 | 图存储与写边 |
| 声明索引（kind → 声明位置） | 代码跳转 UI |
| 版本门（未知版本显式拒绝） | 持久化迁移的具体实现 |
| 绑定/导航/引用完整性（后续批次） | 面板、树、时间轴渲染 |

## 2. 纪律（违反即判红）

1. **BCL-only**：零 `ProjectReference`；不引 `Share.*` / `Strategy.*` / `Operation.*` / `Agent.*` / UI 类型。
2. **零域词**：内核源码不出现 `history` / `task` / `node` / `round` / `prompt` / `slot` / `window` 等具体实体名；层/分类/边一律为不透明令牌。
3. **零执行体**：不读文件、不写库、不调 LLM；声明快照由端口注入。
4. **声明非法即失败**：`CanonCatalog.TryBuild` 返回 false 并给全部故障；不产出半可用目录。
5. **未声明即拒绝**：`TryLevel` / `TryEntityType` / `TryRelation` 未命中一律 false，禁回落默认。
6. **单一所有者**：消费方不得再写第二套 kind/level/edge 映射。
7. **排序确定性**：层序/分类序/边序按声明值排序，重建逐字节稳定。

## 3. 契约速览

```csharp
EntityId(LevelId, Kind, Key)                     // 身份与位置解耦
DocumentVersion(Seq, Revision, Digest, SchemaVersion)  // Seq 管时间轴，Revision 管并发，Digest 只判相等

LevelDeclaration(LevelId, ParentLevelId, ContainsEdgeType, Order)
EntityTypeDeclaration(LevelId, Kind, Order, SelectionMode, Cap, KeyGrammar,
                      Domain, Bucket, Container, StorageTable,
                      WriteFace, DetailFace, Lifecycle, DisplayLoc, SchemaVersion)
RelationTypeDeclaration(Edge, Class, SrcKind, DstKind, Cardinality,
                        Identity, Tombstone, Unique, Revive, Cascade, Display, Version, SchemaVersion)

CanonCatalog.Build(set) / TryBuild(set, out catalog, out faults)   // 唯一构造入口
DeclarationIndex.TryBuild(catalog, sites, ...)                       // 覆盖不足 ⇒ 失败
SchemaVersionGate.Decide(version)                                    // 未知版本 ⇒ Unknown
```

## 4. 声明集来源（方式 A）

声明面为根：`hierarchy.ushar`（层/归属边） + `reference.ushar`（关系类型） + `ui-axis.ushar`（呈现 facet）
→ 生成器产出 `CanonDeclarationSet` 快照（`canon-declarations-v1`）
→ 装配期 `CanonCatalog.Build`（非法即失败）
→ 运行期只读，零解析。

**禁**：在本内核手写第二份 kind/level/edge 表；禁在生成物之外手改。

## 5. 验证

- 单元测试：`Environment/CentralTest/Frame/CSharpTest/Modules.Tests/Canon.Tests`
- 回归别名：`invoke-regression -Test canon`
- 改动后验证：`Invoke-Frame.ps1 -Action invoke-verify -Changed <files>`

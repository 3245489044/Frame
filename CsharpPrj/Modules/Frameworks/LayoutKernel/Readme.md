# Modules.Frameworks.LayoutKernel

UI 智能排布内核。来源：`Operation\FrontEndDriven\Rendering\Layout` 与 `Rendering\Systems\LayoutSystem` 中与平台无关的部分。

## 边界

- 只依赖 BCL + `Modules.Regulation`（复用 `ConvergenceController` 的帧内执行上限与滞留判定）。
- 禁止引用 `System.Windows.Forms` / `System.Drawing` / `ECS.*` / `Share.*` / `Strategy.*`。
- ECS 组件读写、WinForms 控件、宿主装配、日志实现全部留在 FED，经 `Abstractions\LayoutPorts.cs` 的端口注入：
  `IDispatcher` / `ILayoutClock` / `ILayoutTrace` / `IHostMetrics` / `IBoundsSink` / `ISplitterPort`。

## 目录

| 目录 | 职责 |
|---|---|
| `Abstractions` | 值类型（节点/约束/结果/基准戳）+ 端口契约 + `LayoutWorkResult` |
| `Geometry` | 矩形、DPI 换算、宿主几何快照、投影三方判据 |
| `Policies` | 纯策略：行带分配、分割条几何、分栏内容适配 |
| `Scheduling` | latest-wins 队列、收敛阈值（`LayoutConvergencePolicy`）、scope 调度器 |
| `Solving` | 脏块判定、结算趟循环、投影趟循环 |
| `Diagnostics` | 度量值对象 |

## 接线状态（FED 侧均为薄转发，公开 API 不变）

| FED 文件 | 委托目标 |
|---|---|
| `Support\Utils\SplitterMath.cs` | `SplitterGeometryPolicy` |
| `Rendering\Layout\ProjectionStamp.cs` | `ProjectionGuard` |
| `Rendering\Layout\GeometrySnapshot.cs` | 内核 `GeometrySnapshot.Changed` |
| `Rendering\Layout\ProportionalLayoutPolicy.cs` | `ProportionalBandPolicy` |
| `Rendering\Layout\SplitterContentFit.cs` | `SplitterContentFitPolicy` |
| `Rendering\Layout\LayoutScheduler.cs` | `Scheduling.LayoutScheduler`（`IUIDispatcher`→`IDispatcher`、`FrontEndDrivenLog`→`ILayoutTrace`、`RefreshTickMs` 由宿主注入） |
| `Rendering\Layout\LayoutDirtyTracker.cs` | `Solving.LayoutDirtyTracker<Entity>`（算法本体在内核；FED 只提供 `ILayoutModel<Entity>` 适配：成员索引 + 输入映射 + 输入指纹） |
| `Rendering\Systems\LayoutSystem.cs` | `Solving.LayoutSolver`（单节点比例/固定/dock=Fill 矩形）+ `Solving.LayoutPassRunner<Entity>`（结算趟循环）；写回与契约出口留 FED |

尚未接线（内核已具备能力，FED 仍用原实现）：`LayoutProjectionRunner`（FED `LayoutProjector`）。

## 非生产真源声明

`BasicMethod\UniversalLayout` 下的 `LayoutEngine` 标注 `UnwiredFrameworkComponent`（生产调用为 0，保持未接线、不删除），
`Share\Frameworks\LayoutAnalysis` 定位是检查/报告。二者都不是布局真源；本模块是唯一生产实现，禁止在别处再写第三套。

## 登记状态

已登记：`modules.json` → `Modules\Modules.csproj`（`$(Proj_Modules_Frameworks_LayoutKernel)`）→ `ModulesDefinition.md`，
FED 已通过 `ProjectReference` 引用。

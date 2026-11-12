# Modules.Frameworks.LayoutKernel

UI 智能排布内核。来源：`Operation\FrontEndDriven\Rendering\Layout` 与 `Rendering\Systems\LayoutSystem` 中与平台无关的部分。

## 边界

- 只依赖 BCL（后续仅增 `Regulation` 以复用 `ConvergenceController`）。
- 禁止引用 `System.Windows.Forms` / `System.Drawing` / `ECS.*` / `Share.*` / `Strategy.*`。
- ECS 组件读写、WinForms 控件、宿主装配、日志实现全部留在 FED，经 `Abstractions\LayoutPorts.cs` 的端口注入。

## 目录

| 目录 | 职责 |
|---|---|
| `Abstractions` | 值类型（节点/约束/结果/基准戳）与端口契约 |
| `Geometry` | 矩形、DPI 换算、宿主几何快照、投影三方判据 |
| `Policies` | 纯策略：行带分配、分割条几何、分栏内容适配 |
| `Scheduling` | latest-wins 队列、收敛阈值、scope 调度器 |
| `Solving` | 脏块判定、结算趟循环 |
| `Diagnostics` | 度量值对象 |

## 非生产真源声明

`BasicMethod\UniversalLayout` 下的 `LayoutEngine` 已标注 `UnwiredFrameworkComponent`（生产调用为 0），
`Share\Frameworks\LayoutAnalysis` 定位是检查/报告。二者都不是布局真源；本模块是唯一生产实现，禁止在别处再写第三套。

## 登记状态

模块工程尚未登记到 `modules.json` / `Modules.csproj`（由并行会话统一处理）。在登记完成前，FED 侧不添加 `ProjectReference`。

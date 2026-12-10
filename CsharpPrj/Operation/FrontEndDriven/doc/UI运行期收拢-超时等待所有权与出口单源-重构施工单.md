# UI 运行期收拢（超时 / 等待 / 所有权 / 出口）—— 单源化重构施工单

> **定位**：UI 框架的**运行期时序逻辑**目前分散在 4 个所有者、7 处上界声明、2 套"等待结局"分类、2 条布局入口、2 处位图克隆/持有里（全部有 `文件:行` 实证，见 §0.2）。
> 本单把它们**收拢为一套**：一个超时账本、一个结局分类、一个等待执行体、一个所有权模型、一个四态出口。
> **判据载体 = 结构事实**（超时字面量计数、结局枚举数、入口数、失败计数），不含执行者叙述。
> **配套样板**：`Frame/CsharpPrj/Strategy/Refresh/UI刷新通用框架-收拢分散刷新逻辑-重构施工单.md`（同体例：现状→目标→改动文件→骨架→判据→回滚）、`Frame/CsharpPrj/Plate/HtmlViewer/doc/HTML模板资产包化与主题结构化-重构方案.md`（同纪律：只补机制层，不搬领域内容）。
>
> **三条硬约束（贯穿全单）**：
> 1. **只换时序出口，不换领域语义**——`AgentUi_*` 函数名与返回文本、会话页渲染内容、`load` 命令名、日志键名**一字不变**。
> 2. **旧面保留转调**——过渡期旧入口（`BoundedWait` / `BoundedRun` / `WinFormsUiWaitPolicy` / `LayoutSystem.Update()`）**不删除**，内部转调新原语；对拍红可一键回滚。
> 3. **先对拍后切换**——每项先落"旧行为 ≡ 新行为"的对拍断言，全绿才允许把旧实现体改为转调。
>
> **不做什么**：不在本单内改 UI 视觉、不改布局算法、不改 HTML 渲染内容、不引入新框架层（`Strategy`）。本单只在**既有程序集内**收拢实现。

---

## §0 诊断结论

### 0.1 量化：分散到什么程度

| 维度 | 实测 | 复算方式 |
|---|---|---|
| "等一件事最多等多久"的上界声明 | **7 处 / 4 个所有者** | §0.2 表 UI-1；`search-repo -Pattern 'FromSeconds(30),30_000,30000'` |
| "等待结局"的三态分类 | **2 套**（`TimeoutOutcome` / `BoundedRunOutcomeKind`） | `Threading/Wait/BoundedWait.cs`、`Threading/Bounded/BoundedRun.cs` |
| 同一 `30000ms` 字面量 | **3 处**（看门狗 / afterLoad / initCommand） | `TimingDefaults.HangStall`、`ScopeLifecycleAdapter.cs:62`、`InitCommandExecutor.cs:122,143` |
| 布局重算入口 | **2 条**（`LayoutSubsystem` / `LayoutSystem.Update()`） | `LayoutSystem.cs:26-34,187-188,200-203` |
| 位图克隆点 | **2 处**（`Store:162` / `TryGet:139`），其中 `Store` 在锁外 | `SurfaceCardFaceCache.cs:139,155-162` |
| 命令终态写点 | **2 处**（`SetSuccess` / `SetFailure`），弃置后无守卫 | `CommandSystemBase.cs:60`、`CommandSystems.cs:311-315` |
| 生产实测复现次数 | **2/2 次运行**（`021433_11300`、`022504_53672`） | `Data/Logs/runs/<runId>/console.log` |

### 0.2 十条缺陷总表（每条含四字段，详见附录 A）

| ID | 缺陷 | 面 | sev | 一句话矛盾 |
|---|---|---|---|---|
| UI-1 | 超时语义多源，两个 30s 互相覆盖归因 | L1 控制流 / D1 | 高 | 内层 afterLoad 预算 = 外层看门狗阈值 ⇒ 真实原因晚于错误归因生成 |
| UI-2 | "等待结局"两套三态分类 | L1 / D3 | 高 | `Abandoned` 与 `TimedOut/OuterCanceled` 语义不一一对应 |
| UI-3 | 不可取消的工作被当作可超时 | L1 / D4+D6 | 高 | 超时实现成"停止等待"而非"中止工作" ⇒ 迟到写 |
| UI-4 | 布局契约两条入口，生产走 Legacy | L2 / D2 | 高 | 契约自称"唯一入口"，生产每次加载都报 `source=Legacy` |
| UI-5 | 布局零推进只可见不解决 | L1 / D1 | 中 | `passes=0 ∧ remaining=33` 无人负责下一拍 |
| UI-6 | 主题能力声明 > 实现 | L2 / D3 | 中 | `propertyFill=supported` vs `SkinDecorator_unsupported` |
| UI-7 | GDI+ 位图跨主体共享 | L2 / D4 | 高 | 注释称"归帧泵所有"，代码在锁外 clone |
| UI-8 | 帧提交/读回不闭合，quality 仍报 full | L2 / D3 | 高 | `quality=full` 与 `unresolved=true` 同帧 |
| UI-9 | initCommand 失败被吞，`load` 仍判成功 | L1 / D5 | 高 | "渲染成功"与"交互不可用"同时为真 |
| UI-10 | 观测契约自相矛盾 | 观测 / D6 | 低 | 登记在册的日志恒 `emitted=false` |

### 0.3 三条根源（收拢的靶子）

1. **没有超时账本**：每个模块各自写一份上界，谁也不知道谁更大，冲突时先到者改写归因（UI-1/UI-2）。
2. **"超时"被实现成"停止等待"**：令牌在命令层被丢弃、在函数层传 `None`，于是工作继续跑并写回已失效实体（UI-3/UI-9）。
3. **所有权不明**：GDI+ 位图（UI-7）与布局入口（UI-4）都是"两份主体都认为自己可以动"，这是 D4 主体缺陷的两种形态。

---

## §1 收拢目标：六张账，各只剩一个写者

| 账 | 收拢前 | 收拢后（唯一写者） | 消费方 |
|---|---|---|---|
| ① 超时账本 | 7 处声明 / 4 个所有者 | `UiTimeouts`（声明表 + 层级不变式断言） | 封送 / 探针 / 采集 / 看门狗 / afterLoad / 命令预算 |
| ② 结局分类 | 2 套三态枚举 | `UiOutcome`（五态，含 `Abandoned`） | 日志归因 / MarkFailed / 用例判定 |
| ③ 等待执行 | `BoundedWait` + `BoundedRun` 各一套竞速 | `UiOperation.RunAsync`（唯一竞速 + 唯一弃置语义） | 封送 / afterLoad / 命令预算 |
| ④ 所有权 | `Bitmap` 裸引用 + 锁外 clone | `OwnedBitmap`（持有者唯一 + 越界即抛） | 卡面缓存 / 帧合成 / 采集 |
| ⑤ 出口 | `Succeeded` + `Error` 文本混用 | `UiResult`（`Completed/Degraded/Unavailable/Failed`） | `load` / attach / 渲染 |
| ⑥ 入口 | `LayoutSubsystem` 与 `LayoutSystem.Update()` | `LayoutSubsystem`（Legacy 入口 fail-closed） | 内容管线 / 单测缝 |

> **不变式（可执行断言，非注释）**：
> - `UiTimeouts` 内：`Inner < Outer` 对所有嵌套对成立（`AfterLoad < CommandHang`、`MarshalGiveUp < AfterLoad`、`HandleCreate < MarshalGiveUp`）。
> - `UiOutcome` 五态互斥且穷尽；不存在第二个 `enum *Outcome` 表达同一事实。
> - `OwnedBitmap` 在任一时刻恰有一个持有者；跨线程非持有者访问抛结构化异常。
> - `UiResult.Completed` 与 `Unavailable` 互斥；`Succeeded` 不再是独立布尔。

---

## §2 目标架构

### 2.1 三层分解（与既有程序集对齐，不新建工程）

| 层 | 内容 | 落点 |
|---|---|---|
| **L0 运行期原语**（机制，零 UI 领域词） | 超时账本、结局分类、等待执行体、所有权守卫、四态结果 | `Frame\CsharpPrj\Modules\Foundations\Threading\`（`UiTimeouts.cs` / `UiOperation.cs` / `UiOutcome.cs`） |
| **L1 适配**（把既有入口接到原语上） | 封送适配、afterLoad 适配、命令预算适配、卡面缓存所有权适配 | `Plate\HtmlViewer\Html\Transport\` / `Operation\FrontEndDriven\Hosting\` / `Share\Frameworks\SurfacePaint\Hosting\` |
| **L2 组合根**（装配与出口） | `load` 成败单判据、帧 quality 推导、布局单入口 | `Operation\FrontEndDriven\Hosting\LoadRender\` / `Rendering\Systems\` |

> 层合规：L0 不引用 `FrontEndDriven` / `SurfacePaint` / `HtmlViewer`，只依赖 BCL；L1/L2 向下引用，不反向。

### 2.2 目录与核心类型

| 编号 | 职责 | 位置 | 关键类型 |
|---|---|---|---|
| U1 | 超时声明（唯一真源） | `Modules\Foundations\Threading\Time\` | `UiTimeouts`（静态只读表 + `Validate()` 层级断言） |
| U2 | 结局分类（唯一枚举） | `Modules\Foundations\Threading\Wait\` | `UiOutcome`（五态） |
| U3 | 等待执行（唯一竞速） | `Modules\Foundations\Threading\Wait\` | `UiOperation.RunAsync<T>(step, outer)` / `UiBudget` / `UiStep<T>` |
| U4 | 弃置守卫（唯一写前判据） | 同上 | `UiSettlement`（`AllowsWrite` / `MarkWritten()`） |
| U5 | 所有权（唯一持有者） | `Modules\Foundations\Graphics\` | `OwnedBitmap`（`Transfer()` / `Lease()` / 越界守卫） |
| U6 | 四态结果（唯一出口） | `Modules\Foundations\Threading\Wait\` | `UiResult<T>`（`Completed / Degraded / Unavailable / Failed`） |

> 命名沿用既有前缀（`Ui*`）与既有目录（`Threading\Wait` / `Threading\Bounded` 已存在），避免新增"第 5 种等待命名"。

### 2.3 旧原语的处置（不删除，转调）

| 旧 | 处置 | 说明 |
|---|---|---|
| `BoundedWait` + `WaitBound` | 保留为 `UiOperation` 的**内部实现细节**；对外不再暴露 `TimeoutOutcome` | `UiThreadMarshaler` / `ScopeLifecycleAdapter` 改为只读 `UiResult` |
| `BoundedRun` | 同上；`BoundedRunOutcomeKind` 标记 `[Obsolete("内部实现；对外用 UiOutcome")]` | `ExecutionBudgetPolicy` 保留三态映射到 `UiOutcome` 的**唯一转换点** |
| `WinFormsUiWaitPolicy` | 保留，定位为**断言器**（UI 线程同步等待禁止），由 `UiOperation` 调用 | 不再承担"等待实现"职责 |
| `TimingDefaults.HangStall` | 值迁入 `UiTimeouts.CommandHang`；旧符号保留转调 | 防外部消费方断裂 |
| `LayoutSystem.Update()` | 保留签名，内部转调 `LayoutSubsystem.RequestReflow` | 过渡期；`EnforceGeometryContracts=true` 时 fail-closed |

---

## §3 单一契约设计（代码骨架）

### 3.1 超时账本 `UiTimeouts`（唯一声明点）

```csharp
#nullable enable
namespace Modules.Threading.Time;

/// <summary>UI 运行期超时的唯一声明表。
/// <para>层级不变式：任一嵌套对满足 Inner &lt; Outer（内层先落定，外层才有资格收尾）。</para>
/// <para>禁在消费点写 FromSeconds/30_000 字面量：本表是唯一写者（判据见 §6.1 C1）。</para></summary>
public static class UiTimeouts
{
    // 单次交互动作（UI 线程内）
    public static readonly TimeSpan CardCapture    = TimeSpan.FromMilliseconds(2_000);  // 帧采集封送
    public static readonly TimeSpan HandleCreate   = TimeSpan.FromSeconds(2);           // 句柄强制创建
    public static readonly TimeSpan LoopbackProbe  = TimeSpan.FromSeconds(3);           // HTML 回流探针（×3 次）
    public static readonly TimeSpan MarshalGiveUp  = TimeSpan.FromSeconds(10);          // 跨线程封送放弃

    // 一次命令 / 一次加载（跨相位）
    public static readonly TimeSpan CommandSlow    = TimeSpan.FromSeconds(15);          // 慢告警
    public static readonly TimeSpan AfterLoad      = TimeSpan.FromSeconds(30);          // afterLoad / initCommands
    public static readonly TimeSpan CommandHang    = TimeSpan.FromSeconds(45);          // 看门狗判卡（必须 > AfterLoad）
    public static readonly TimeSpan AsyncCommandDefault = TimeSpan.FromMinutes(5);      // 未声明 timeout 的命令上界

    /// <summary>层级不变式（装配期一次；破坏即 fail-fast，不靠注释）。</summary>
    public static void Validate()
    {
        Require(HandleCreate,  MarshalGiveUp, nameof(HandleCreate));
        Require(MarshalGiveUp, AfterLoad,     nameof(MarshalGiveUp));
        Require(AfterLoad,     CommandHang,   nameof(AfterLoad));
        Require(CommandSlow,   CommandHang,   nameof(CommandSlow));
    }

    private static void Require(TimeSpan inner, TimeSpan outer, string name)
    {
        if (inner >= outer)
            throw new InvalidOperationException($"UI 超时层级违约：{name}({inner}) 必须 < {outer}（内层先落定）");
    }
}
```

> **关键改动**：`CommandHang` 由 30s 提到 **45s**。这不是"调大数字"，而是恢复层级语义——`AfterLoad` 必须在看门狗之前落定，否则 02:14 的归因覆盖会原样复发（证据：`ScopeLifecycleAdapter.cs:62` 与日志 `hangThresholdMs=30000`）。

### 3.2 结局分类 `UiOutcome`（唯一枚举）

```csharp
namespace Modules.Threading.Wait;

/// <summary>一次 UI 等待的终态（唯一分类）。
/// <para>Abandoned = 预算到期且工作未响应取消（弃置）；出现即禁止后续终态写入。</para></summary>
public enum UiOutcome { Completed, Degraded, TimedOut, Cancelled, Abandoned, Faulted }
```

| 旧值 | 新值 | 语义差别 |
|---|---|---|
| `TimeoutOutcome.Completed` | `Completed` | 一致 |
| `TimeoutOutcome.Cancelled` | `Cancelled` | 一致（外部令牌） |
| `TimeoutOutcome.Abandoned` | `Abandoned` | 保留"弃置"语义（工作仍在跑） |
| `BoundedRunOutcomeKind.TimedOut` | `TimedOut` | 一致（本地预算） |
| `BoundedRunOutcomeKind.OuterCanceled` | `Cancelled` | 合并到同一语义（不再区分"外层"文案） |

### 3.3 等待执行体 `UiOperation`（唯一竞速 + 唯一弃置语义）

```csharp
namespace Modules.Threading.Wait;

public readonly record struct UiBudget(TimeSpan Limit, bool AbandonOnTimeout = true);

/// <summary>一次 UI 等待：预算 + 外部令牌 + 唯一竞速 + 弃置判定。
/// <para>全部消费点（封送 / afterLoad / 命令预算）只经此入口，禁各自 Task.WhenAny。</para></summary>
public static class UiOperation
{
    public static async Task<UiResult<T>> RunAsync<T>(
        UiBudget budget, string label,
        Func<CancellationToken, Task<T>> body,
        CancellationToken outer = default)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(outer);
        var work = body(linked.Token);

        var finished = await Task.WhenAny(work, Task.Delay(budget.Limit, linked.Token)).ConfigureAwait(false);
        if (finished == work)
        {
            try { return UiResult<T>.Completed(await work.ConfigureAwait(false)); }
            catch (OperationCanceledException) when (outer.IsCancellationRequested) { return UiResult<T>.Cancelled(label); }
            catch (Exception ex) { return UiResult<T>.Failed(label, ex); }
        }

        if (outer.IsCancellationRequested) return UiResult<T>.Cancelled(label);

        linked.Cancel();                       // 本次唯一取消实施点
        if (!budget.AbandonOnTimeout) return UiResult<T>.TimedOut(label, budget.Limit);

        // 极短收尾窗口：响应取消 ⇒ TimedOut；仍不返回 ⇒ Abandoned（弃置，禁写终态）。
        var grace = await Task.WhenAny(work, Task.Delay(TimeSpan.FromMilliseconds(200))).ConfigureAwait(false);
        return grace == work ? UiResult<T>.TimedOut(label, budget.Limit) : UiResult<T>.Abandoned(label, budget.Limit);
    }
}
```

### 3.4 弃置守卫 `UiSettlement`（唯一写前判据）

```csharp
namespace Modules.Threading.Wait;

/// <summary>终态写入的唯一守卫：Abandoned / Cancelled / Faulted 后一律不允许写"成功"。
/// <para>反例（修复前）：LoadSystem 在命令已被弃置后仍执行 SetSuccess，命中已失效实体
/// Entity(51:0) ⇒ UnobservedTaskException。</para></summary>
public sealed class UiSettlement
{
    private int _written;
    public bool AllowsWrite { get; private set; } = true;

    public void Seal(UiOutcome outcome)
        => AllowsWrite = outcome is UiOutcome.Completed or UiOutcome.Degraded or UiOutcome.TimedOut;

    public bool TryWrite(Action write)
    {
        if (!AllowsWrite || Interlocked.Exchange(ref _written, 1) != 0) return false;
        write();
        return true;
    }
}
```

消费形态（`LoadSystem`）：

```csharp
var result = await UiOperation.RunAsync(
    new UiBudget(UiTimeouts.AsyncCommandDefault), "load", RenderAsync, cancellationToken).ConfigureAwait(false);

var settlement = new UiSettlement();
settlement.Seal(result.Outcome);
settlement.TryWrite(() => result.IsSuccess
    ? SetSuccess(entity, result.Value ?? string.Empty)
    : SetFailure(entity, $"load: {result.Reason}"));
```

> 判据：`Abandoned` ⇒ `AllowsWrite=false` ⇒ 写点计数为 0（02:14 的迟到写不再发生）。

### 3.5 所有权 `OwnedBitmap`（唯一持有者）

```csharp
namespace Modules.Foundations.Graphics;

/// <summary>GDI+ 位图的所有权载体：持有者唯一，跨线程非持有者访问即抛。
/// <para>存在的理由：GDI+ 对象非线程安全，裸 Bitmap 跨主体共享会抛
/// "Object is currently in use elsewhere" 且无归因（SurfaceCardFaceCache.cs:162 实测）。</para></summary>
public sealed class OwnedBitmap : IDisposable
{
    private readonly int _ownerThreadId = Environment.CurrentManagedThreadId;
    private Bitmap? _bitmap;

    public OwnedBitmap(Bitmap bitmap) => _bitmap = bitmap ?? throw new ArgumentNullException(nameof(bitmap));

    public Bitmap Bitmap => Environment.CurrentManagedThreadId == _ownerThreadId
        ? _bitmap ?? throw new ObjectDisposedException(nameof(OwnedBitmap))
        : throw new InvalidOperationException(
            $"OwnedBitmap 跨线程访问：owner={_ownerThreadId}, current={Environment.CurrentManagedThreadId}");

    /// <summary>把所有权交给当前线程（克隆一次，原持有者不再触碰）。</summary>
    public OwnedBitmap TransferToCurrent()
    {
        var clone = (Bitmap)Bitmap.Clone();   // 仍在持有者线程内执行
        Dispose();
        return new OwnedBitmap(clone);
    }

    public void Dispose() { _bitmap?.Dispose(); _bitmap = null; }
}
```

对 `SurfaceCardFaceCache.Store` 的两种落地（按风险从低到高）：

| 方案 | 做法 | 风险 |
|---|---|---|
| **A（首选）相位前置** | `SurfaceCardDelivery.Commit` 在把 face 提交给后端**之前**写缓存；clone 时无人绘制 | 低（不动所有权类型） |
| **B 所有权移交** | `Store(OwnedBitmap face)` → `TransferToCurrent()` 后 clone；帧泵交出所有权 | 中（改签名） |

### 3.6 四态出口 `UiResult`（唯一结果）

```csharp
namespace Modules.Threading.Wait;

public readonly record struct UiResult<T>(UiOutcome Outcome, T? Value, string Label, string? Reason)
{
    public bool IsSuccess     => Outcome is UiOutcome.Completed or UiOutcome.Degraded;
    public bool IsUnavailable => Outcome is UiOutcome.TimedOut or UiOutcome.Abandoned or UiOutcome.Cancelled;

    public static UiResult<T> Completed(T value) => new(UiOutcome.Completed, value, "", null);
    public static UiResult<T> Degraded(T value, string reason) => new(UiOutcome.Degraded, value, "", reason);
    public static UiResult<T> TimedOut(string label, TimeSpan limit) => new(UiOutcome.TimedOut, default, label, $"超过 {limit.TotalMilliseconds:F0}ms");
    public static UiResult<T> Abandoned(string label, TimeSpan limit) => new(UiOutcome.Abandoned, default, label, $"超过 {limit.TotalMilliseconds:F0}ms 且未响应取消");
    public static UiResult<T> Cancelled(string label) => new(UiOutcome.Cancelled, default, label, "被外部取消");
    public static UiResult<T> Failed(string label, Exception ex) => new(UiOutcome.Faulted, default, label, $"{ex.GetType().Name}: {ex.Message}");
}
```

> `LoadRenderResult.Succeeded` 改为 `=> Result.IsSuccess` 的**投影**，不再独立赋值；`initCommands` 的 `UiOutcome` 参与合并（见 U6）。

出口四态与内部六态是**唯一映射**（不是第二套分类）：

| 内部 `UiOutcome` | 对外出口 | 语义 |
|---|---|---|
| `Completed` | `Completed` | 成功且完整 |
| `Degraded` | `Degraded` | 可用但有可见缺口 |
| `TimedOut` | `Unavailable` | 预算到期（本地责任） |
| `Abandoned` | `Unavailable` | 到期且未响应取消（禁止写终态） |
| `Cancelled` | `Unavailable` | 外部取消 |
| `Faulted` | `Failed` | 函数体异常 |

> 映射函数唯一：`UiResult.Export => UiOutcome switch { ... }`；禁在消费点各自用三元表达式折叠。

---

## §4 收拢映射表（旧 → 新，逐条可对账）

### 4.1 超时声明（7 → 1）

| # | 旧声明点 | 旧值 | 新字段 |
|---|---|---|---|
| 1 | `UiThreadMarshaler.cs:28,32` | 10s（+host hint） | `UiTimeouts.MarshalGiveUp` |
| 2 | `LoopbackProbe.cs:20-22` | 3s × 3 | `UiTimeouts.LoopbackProbe` |
| 3 | `HtmlAttachmentCoordinator.cs:294` | 2s | `UiTimeouts.HandleCreate` |
| 4 | 采集封送（日志 `timeoutMs=2000`；发射点 `SurfaceCaptureBeat.cs:139`） | 2s | `UiTimeouts.CardCapture` |
| 5 | 命令看门狗（`TimingDefaults.HangStall` / 日志 `hangThresholdMs=30000`） | 30s | `UiTimeouts.CommandHang`（**45s**） |
| 6 | `ScopeLifecycleAdapter.cs:62` | 30s | `UiTimeouts.AfterLoad`（30s） |
| 7 | `InitCommandExecutor.cs:122,143` | 30s | `UiTimeouts.AfterLoad` |
| 8 | `CommandCoordinator.cs:55` | 300s | `UiTimeouts.AsyncCommandDefault` |

> 合并后 `AfterLoad` 仍为 30s，但**唯一**且 `< CommandHang(45s)`；两个 30s 同值竞争的病灶消失。

### 4.2 结局分类（2 → 1）

| 旧类型 | 旧成员 | 新 `UiOutcome` |
|---|---|---|
| `TimeoutOutcome`（`Threading/Wait/BoundedWait.cs`） | `Completed` / `Cancelled` / `Abandoned` | `Completed` / `Cancelled` / `Abandoned` |
| `BoundedRunOutcomeKind`（`Threading/Bounded/BoundedRun.cs`） | `Completed` / `TimedOut` / `OuterCanceled` | `Completed` / `TimedOut` / `Cancelled` |

> 转换点唯一：`ExecutionBudgetPolicy` 内部把 `BoundedRunOutcomeKind` 映射为 `UiOutcome`；对外不再暴露旧枚举。

### 4.3 其余收拢

| 事实 | 旧 | 新 |
|---|---|---|
| 布局入口 | `LayoutSystem.Update()`（Legacy）与 `LayoutSubsystem` 并存 | `LayoutSubsystem` 唯一；`Update()` 转调；`EnforceGeometryContracts=true` 时直接抛 |
| 卡面克隆 | `SurfaceCardFaceCache.Store` 锁外 `face.Clone()`（`:162`） | `SurfaceCardDelivery.Commit` 相位前置（把缓存写入移到提交前） |
| 命令终态写 | `LoadSystem` 丢弃令牌（`CommandSystems.cs:267-268`）后写 `SetSuccess` | `UiOperation` 传令牌 + `UiSettlement.TryWrite` |
| initCommand 失败 | 只 `Log` 后退（`InitCommandExecutor.cs:153-159`） | 合并进 `load` 的 `UiOutcome`，失败即 `load` 失败 |
| 帧质量 | `quality=full` 独立赋值 | 由 `produced/current/submittedNotRead/readbackRejected` 推导；`unresolved=true` ⇒ 不得 `full` |
| 观测契约 | `GraphSliceTapAttached` 恒 `emitted=false` | 修正 role/level 冲突（`fde_log_messages.json` 与发射点同源） |

---

## §5 施工项

> 每项格式：**现状（cite）→ 目标 → 改动文件 → 判据 → 回滚**。
> 批次纪律：诊断→编辑→验证，验证只用 `Invoke-Frame.ps1 -Action invoke-verify`（单入口）。

### U1 超时账本单源 + 层级不变式

- **现状**：7 处声明、两个 30s 同值不同主（§4.1）。
- **目标**：`UiTimeouts` 为唯一写者；装配期 `Validate()`；`CommandHang > AfterLoad`。
- **改动文件**：新增 `Modules\Foundations\Threading\Time\UiTimeouts.cs`；消费点改引用：`UiThreadMarshaler.cs`、`LoopbackProbe.cs`、`HtmlAttachmentCoordinator.cs`、`SurfaceCaptureBeat.cs`、`CommandCoordinator.cs`、`ScopeLifecycleAdapter.cs`、`InitCommandExecutor.cs`。
- **判据**：
  - `search-repo -Pattern 'TimeSpan.FromSeconds\(30\)|TimeSpan.FromMilliseconds\(30_000\)|30000'` 命中 **仅** `UiTimeouts.cs`（其余 0）。
  - 装配期 `UiTimeouts.Validate()` 抛异常计数 = 0。
- **负对照**：临时把 `AfterLoad` 改为 60s ⇒ `Validate()` 必须抛（若通过 = 判据空转）。
- **回滚**：`UiTimeouts` 保留旧符号转调，删除新增文件即回到原状（消费点仍引用旧常量名）。

### U2 结局分类单源

- **现状**：两套三态枚举（§4.2），语义不一一对应。
- **目标**：`UiOutcome` 唯一；旧枚举 `[Obsolete]` 且只在 `ExecutionBudgetPolicy` 内转换。
- **改动文件**：新增 `Modules\Foundations\Threading\Wait\UiOutcome.cs`；`BoundedWait.cs` / `BoundedRun.cs` 加 `[Obsolete]`；`ExecutionBudgetPolicy.cs` 加唯一转换点；`UiThreadMarshaler.cs:316-330` 改读 `UiResult`。
- **判据**：`search-repo -Pattern 'TimeoutOutcome|BoundedRunOutcomeKind'` 命中数 ≤ 4（声明 2 + 转换 2），且无消费点直读。
- **回滚**：转换点保留双向映射，`UiOperation` 内部仍用 `BoundedWait`。

### U3 弃置即终止（令牌贯通 + 写前守卫）

- **现状**：`InitCommandExecutor` 30s 只停等待；`ConversationListHtmlAsync` 传 `None`（`Task.cs:291`）；`LoadSystem` 丢弃 token；弃置后 `SetSuccess` 命中失效实体（`Entity(51:0)`）。
- **目标**：`UiOperation.RunAsync` 唯一竞速；`Abandoned ⇒ UiSettlement.AllowsWrite=false`；令牌一路贯通到渲染链。
- **改动文件**：`CommandSystems.cs`（`LoadSystem` 三参重载真正使用 token）、`ScopeLifecycleAdapter.cs`（afterLoad 走 `UiOperation`）、`InitCommandExecutor.cs`（失败冒泡）、`AgentUiLibraryConversation.Task.cs`（`CancellationToken.None` → 传入 ct）。
- **判据**：
  - 复跑 `plan_act_verify_local_llm_test.json`，`Unobserved Task Exception` 计数 = **0**。
  - 注入 30s 挂起函数的负对照：`load` 必须 `Succeeded=false`，且 `command-hang` 行携带 `Abandoned` 归因。
- **回滚**：`UiSettlement` 默认 `AllowsWrite=true`（旧行为），仅保留日志。

### U4 卡面位图所有权

- **现状**：`SurfaceCardFaceCache.Store` 锁外 `face.Clone()`（`:162`）；实测 `Image.Clone → GDI+ Object is currently in use elsewhere`。
- **目标**：clone 相位前移（方案 A）或 `OwnedBitmap` 移交（方案 B）；两方案二选一，禁并存。
- **改动文件**：`SurfaceCardDelivery.cs:174`、`SurfaceCardFaceCache.cs:139,162`、`SurfaceFrameComposer.Delivery.Batch.cs:113`。
- **判据**：
  - 手工加载 `AgentRuntimeUI.json` 到 `sideContainer` 复跑 3 次：`surface.refresh.failed.card` 计数 = **0**。
  - `surface.capture.marshal_timeout.queue` 的 `reason=release-failed` 计数 = 0。
  - `Executor_UIThreadException`（`Control.EndInvoke`）计数 = 0。
- **负对照**：临时把 `OwnedBitmap.Bitmap` 的线程校验去掉 ⇒ 不得视为通过（守卫存在性检查）。
- **回滚**：方案 A 只改调用顺序，回滚 = 还原一行调用位置。

### U5 布局单入口（Legacy fail-closed）

- **现状**：`LayoutSystem.Update()` 以 `LayoutEntrySource.Legacy` 记账（`LayoutSystem.cs:200-203`）；两次运行均报 `LayoutContract_entry_bypassed source=Legacy`。
- **目标**：`LayoutSubsystem` 唯一入口；`Update()` 在 `EnforceGeometryContracts=true` 时直接抛，不再只计数 + Warn。
- **改动文件**：`Rendering\Systems\LayoutSystem.cs`（`Update()` / `RecordEntry`）、`LayoutSubsystem`（内容管线的 `RequestReflow` 接线）。
- **判据**：
  - 启动 + 加载配置复跑：`LayoutContract_entry_bypassed` 计数 = **0**。
  - `EntryContractViolations` 计数 = 0（现仅计数不阻断）。
- **负对照**：单测缝（`EnforceGeometryContracts=false`）仍允许直调 `Update()` ⇒ 不得因本项而红（区分生产/单测）。
- **回滚**：阈值开关 `UiRuntimeContract.LayoutLegacyStrict`（true/false）单点控制。

### U6 `load` 成败单判据（initCommand 失败必须冒泡）

- **现状**：`InitCommandExecutor` 失败只 `Log` 后退（`:153-159`）⇒ `ExecuteAllAsync` 正常完成 ⇒ `LoadSystem` 落 `SetSuccess`（`CommandSystems.cs:311-315`），"渲染成功"与"交互不可用"同时为真。
- **目标**：`afterLoad` 的 `UiOutcome` 参与合并；任一 initCommand `IsUnavailable|Failed` ⇒ `load` 的 `Succeeded=false`。
- **改动文件**：`InitCommandExecutor.cs`（返回 `UiResult`，不再吞）、`ScopeLifecycleAdapter.cs:179-201`（合并结论）、`CommandSystems.cs:311-319`、`LoadRenderResult`（`Succeeded` 改为投影）。
- **判据**：
  - 注入"30s 挂起 + output 写回"的负对照：`load` 结果必须 `Succeeded=false`，且 `ExecutionResultFailureRoot` 指向 initCommand。
  - `Succeeded=true ∧ initCommand failed 计数` = 0（同一次 load 内互斥）。
- **回滚**：`InitCommandFailurePolicy=Warn|Fail` 声明位（默认先 `Warn` 对拍，再翻 `Fail`）。

### U7 帧质量由缺口推导（禁止 `full ∧ unresolved`）

- **现状**：`quality=full` 与 `submittedNotRead=24/20/3`、`unresolved=true` 同帧共现（两次运行）。
- **目标**：`quality` = `f(produced, current, submittedNotRead, readbackRejected)`；`unresolved=true` ⇒ 至多 `degraded`。
- **改动文件**：`SurfaceFrameComposer`（quality 推导单点）、`surface-frame-health-v5` 出口。
- **判据**：同帧 `quality=full ∧ unresolved=true` 共现计数 = **0**；`glassFidelity=unknown` 时 `quality` 不得为 `full`。
- **负对照**：合成 1 帧人为置 `submittedNotRead=1` ⇒ 必须输出 `degraded`（判据不可空转）。
- **回滚**：`FrameQualityPolicy` 开关（`derived` / `legacy`）。

### U8 观测契约自洽

- **现状**：`log-contract.violation role-level-conflict msgId='GraphSliceTapAttached' ... emitted=false`（两次运行均现）；`[折叠] 同键打印 3/4 次` 只降噪不除源。
- **目标**：登记在册的 msgId 必能发射；同键重复由发射点去重（`LogEmissionGate`），不由日志面板折叠兜底。
- **改动文件**：`fde_log_messages.json`（role/level 对齐 `check12`）、`GraphSliceTap` 发射点、折叠器（只保留纯展示职责）。
- **判据**：`log-contract.violation` 计数 = 0；同键 `[折叠]` 条目数 = 0。
- **回滚**：词表变更走 `LogMessagesRegistry.json` 版本化，回滚 = 还原词表条目。

---

## §6 验收判据（非本单交付物）

### 6.1 判据清单（落地方式待授权；本单不产出脚本）

> 本节只登记"怎么判合格"。**本单不新增任何脚本、不改任何门禁配置**；落地时优先复用既有 `Invoke-Frame.ps1 -Action invoke-gatecheck` 与既有 `Check-*.ps1` 能力，确需新增脚本时单独立项并取得授权。

| 检查 | 判据（结构事实） | 失败后果 |
|---|---|---|
| C1 超时单源 | `FromSeconds(30)` / `30_000` / `30000` 命中仅 `UiTimeouts.cs` | 阻断 |
| C2 层级不变式 | `UiTimeouts.Validate()` 反射调用通过（`AfterLoad < CommandHang`） | 阻断 |
| C3 结局单源 | `TimeoutOutcome` / `BoundedRunOutcomeKind` 命中 ≤ 4（声明 + 转换） | 阻断 |
| C4 布局单入口 | 生产路径 `LayoutEntrySource.Legacy` 命中 = 0（单测缝白名单） | 阻断 |
| C5 弃置守卫存在 | `UiSettlement.TryWrite` 在 `LoadSystem` / `SurfaceCardDelivery` 各 ≥1 调用点 | 阻断 |
| C6 质量推导 | `quality=` 字面量赋值点 = 1（推导函数内） | 阻断 |

> 负对照（必跑）：对 C1 注入 `30000` 临时文件、对 C2 把 `AfterLoad` 改 60s、对 C3 增加第三个 `*Outcome` 枚举 —— 三者必须判红；若任一通过 ⇒ 判据空转，门禁不得上线。

### 6.2 运行期判据（复跑两次真实场景）

| 场景 | 判据（计数必须为 0） |
|---|---|
| 脚本 `plan_act_verify_local_llm_test.json` | `Unobserved Task Exception`；`command-hang` 且归因为 `被外层取消`；`executedCommands` 之外的 `skipped`（除剧本声明） |
| 手工加载 `AgentRuntimeUI.json` → `sideContainer` ×3 | `surface.refresh.failed.card`；`release-failed`；`Executor_UIThreadException`；`quality=full ∧ unresolved=true` |
| 启动 | `LayoutContract_entry_bypassed`；`log-contract.violation` |

> 判据来源 = `Data/Logs/runs/<runId>/console.log`（结构字段，非人工解读）；每条给出 runId 与计数字段名。

### 6.3 与既有门禁的关系

| 既有门禁 | 本单影响 |
|---|---|
| `Check-CallGovernance.ps1` | 不变（本单不新增 shell 调用面） |
| `Check-VerifySingleShot.ps1` | 不变（验证仍单入口） |
| `Check-DimensionReduction.ps1` | 本单**降低**维度：写原语 7→1、分类 2→1、入口 2→1 ⇒ 棘轮只降不升 |
| `GeneratedArtifactsDrift` | 若 `fde_log_messages.json` 为生成物，须走生成器而非手改 |

---

## §7 风险与例外（封闭枚举，禁"视情况"）

| # | 例外 | 边界 | 为什么允许 |
|---|---|---|---|
| E1 | 单测缝 `EnforceGeometryContracts=false` 时直调 `LayoutSystem.Update()` | 仅测试工程；生产装配恒 true | 单测需要一个不依赖宿主的几何入口（原设计如此） |
| E2 | `BoundedWait` / `BoundedRun` 作为 `UiOperation` 的内部实现保留 | 不对外暴露旧枚举 | 避免一次性重写竞速逻辑带来的回归面 |
| E3 | WinForms 原生 `dock != Fill` 由原生接管，不进 `LayoutSolver` | 仅该分支 | 原生布局语义不可在托管侧复刻 |
| E4 | `OwnedBitmap` 允许在同线程内多次 `Clone()` | 同线程 | 同线程克隆不触发 GDI+ 竞用 |
| E5 | 黄金样本/原始输出不参与"质量推导" | 仅观测 | 原始输出是取证面，不是渲染结果 |

> 反例（**不允许**）：以"影响面广 / 先保住现状 / 时间紧"为理由跳过 U3/U4；以"日志里看不出来"替代计数判据。

## §8 里程碑（4 批，每批可独立验收/回滚）

| 批 | 内容 | 入口 | 出口判据 |
|---|---|---|---|
| B1 | U1 超时账本 + U2 结局分类（纯声明与转换，不改行为） | `UiTimeouts.Validate()` 装配接线 | C1/C2/C3 通过；行为对拍（两场景日志字段无差异） |
| B2 | U3 弃置即终止 + U6 `load` 单判据 | `UiOperation` + `UiSettlement` | `UnobservedTaskException`=0；负对照 load=false |
| B3 | U4 卡面所有权 + U7 质量推导 | `SurfaceCardDelivery.Commit` 相位 | 三项计数=0；`full ∧ unresolved`=0 |
| B4 | U5 布局单入口 + U8 观测自洽 | `LayoutSubsystem` | 两项计数=0；判据 C4/C6 通过 |

> 顺序不可逆：B1 只声明不动行为，B2 起才改执行体。任一批红灯 ⇒ 停在该批，不允许"下一批顺带修"。

---

## 附录 A：十条缺陷的四字段（可逐条复核）

| ID | cite（结构事实 ×2） | conf | excl | src |
|---|---|---|---|---|
| UI-1 | `ScopeLifecycleAdapter.cs:62`（30s）× `CommandCoordinator.cs:55` + 日志 `hangThresholdMs=30000`；02:15:36.395 ↔ 02:15:36.642 先后序 | 已证实 | 排除"日志时间戳漂移"（同进程单调时钟） | 源码行 + `runs\20261211_021433_11300\console.log` |
| UI-2 | `Threading/Wait/BoundedWait.cs`（`TimeoutOutcome`）× `Threading/Bounded/BoundedRun.cs`（`BoundedRunOutcomeKind`） | 已证实 | 排除"两者是同一枚举的类型别名"（成员集不等） | 两文件声明 |
| UI-3 | `CommandSystems.cs:267-268`（丢弃 token）× `InitCommandExecutor.cs:153-159`（失败只记日志）；产物 `Executor_UnobservedTaskException.log` 栈 | 已证实 | 排除"异常来自别处"（栈顶 `LoadSystem.SetSuccess`） | 源码行 + artifact |
| UI-4 | `LayoutSystem.cs:26-34`（唯一入口声明）× `:200-203`（Legacy 记账）；两 run 的 `LayoutContract_entry_bypassed source=Legacy` | 已证实 | 排除"仅单测触发"（生产 run 复现 2/2） | 源码行 + 两份 console.log |
| UI-5 | `LayoutVerdict.cs:29-33`（`Unsettled=Remaining>0`）× 日志 `passes=0, remaining=33` | 已证实 | 排除"日志来自旧版本"（两 run 均现） | 源码行 + console.log |
| UI-6 | `SkinAppearance_ContractVerdict propertyFill=supported` × `SkinDecorator_unsupported ... channel=property` | 已证实 | 排除"不同控件类"（同为 Label/GroupBox 属性通道） | console.log 两行 |
| UI-7 | `SurfaceCardFaceCache.cs:155`（注释：归帧泵）× `:162`（锁外 Clone）；artifact 栈 5 行 | 已证实 | 排除"设备丢失"（该分支有 `_cloneFailures`，此处是 `Store` 抛出） | 源码行 + `022510767-...-surface.refresh.failed.card.log` |
| UI-8 | 日志 `quality=full` × `submittedNotRead=20/24`、`unresolved=true` | 已证实 | 排除"不同帧拼接"（同一 `surface.frame.composed` 行内字段） | console.log 同帧行 |
| UI-9 | `InitCommandExecutor.cs:153-159`（吞）× `CommandSystems.cs:311-315`（SetSuccess） | 已证实 | 排除"SetSuccess 来自其他命令"（artifact 栈明确 `LoadSystem`） | 源码行 + artifact |
| UI-10 | `fde_log_messages.json` 中 `surface.refresh.failed.card` / `GraphSliceTapAttached` 登记 × 日志 `emitted=false` | 已证实 | 排除"未注册 msgId"（词表命中） | 词表 + console.log |

## 附录 B：复算命令（逐条可跑）

```powershell
# ① 超时字面量分布（目标：仅 UiTimeouts.cs 命中）
Frame\Invoke\Invoke-Frame.ps1 -Action search-repo -Pattern 'FromSeconds(30),30_000,30000' -Repo Frame -List

# ② 结局枚举分布（目标：≤4 处，全在声明+转换）
Frame\Invoke\Invoke-Frame.ps1 -Action search-repo -Pattern 'TimeoutOutcome,BoundedRunOutcomeKind' -Repo Frame -List

# ③ 卡面失败/读回缺口（目标：0）
Frame\Invoke\Invoke-Frame.ps1 -Action search-repo -Pattern 'surface.refresh.failed.card,release-failed,Executor_UIThreadException' -Repo Frame -List

# ④ 运行期计数（读 run 目录，不在本单内新增 shell 面）
#    Data\Logs\runs\<runId>\console.log 内按字段计数：
#    Unobserved Task Exception / LayoutContract_entry_bypassed /
#    submittedNotRead / unresolved=true / quality=full
```

> 复算口径：③ 是**代码面**命中（发射点存在性）；④ 是**运行面**计数（实际发生）。两者都绿才算通过，缺一判 `⊥`。

---

## 附录 C：与既有规则的对应

| 本单条目 | 对应规则 |
|---|---|
| U1 超时账本 | `axioms:AX.TerminationPriority`（预算终止只读 fatal，阈值不可外置）· `project.md §1.12`（数值单源） |
| U2 结局单源 | `axioms:Strategy.SingleImplementation`②（判据实现点 = 1） |
| U3 弃置即终止 | `axioms:AX.FailureBudgetEscalation`（写账单点）· `formula:SM.EffectiveFaceAssertion`（完成判据非"我编译了"） |
| U4 所有权 | `axioms:SEP.DeterministicCoreDisjoint`·`axioms:SEP.JudgmentCarrierStructural`（载体=结构事实） |
| U5 布局单入口 | `axioms:AX.StateRootSingleSource`（单根）· `ANTI-DUAL-PATH` |
| U6 load 单判据 | `axioms:AX.NoSilentOutlet`（失败不得静默折叠成成功） |
| U7 质量推导 | `axioms:AX-META.FormatFidelity`（可比指标不得与事实相反） |
| U8 观测自洽 | `axioms:AX-StructuralGrounding`（登记即须可发射） |







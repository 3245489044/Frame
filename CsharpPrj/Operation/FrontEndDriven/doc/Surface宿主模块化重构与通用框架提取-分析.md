# Surface 宿主模块化重构与通用框架提取分析

> 分析对象：
> - `Operation/FrontEndDriven/Hosting/WinForms/Paint/Carrier/Refresh/SurfaceRefreshHost.cs`（3533 行）
> - `Operation/FrontEndDriven/Hosting/WinForms/Paint/Carrier/Present/SurfaceWindowBackdropSource.cs`（908 行）
>
> 分析性质：只读分析，不包含代码改动。
> 目标：判断如何做模块化优化，以及哪些机制应提取为基础通用框架。

---

## 0. 结论摘要

这两个文件的问题不是“代码写乱了”，而是**职责边界失守**：

1. `SurfaceRefreshHost` 已经从“窗口级 Surface 刷新接线点”，膨胀成注册表、装配器、调度器、采集器、交付器、遥测器、呈现状态机、指针发布器的集合。
2. `SurfaceWindowBackdropSource` 已经从“窗口级背板 producer”，膨胀成静态服务、缓存、像素采样、签名哈希、失败帧管理、控制树绘制、证据发射的集合。
3. 通用机制其实已经大量外提：
   - `Strategy.SurfaceHosting`：单飞、装配壳、封送协议、证据出口、帧报告；
   - `Share.SurfacePaint.Hosting`：帧推进协议、快照存储、背板分类、背板场契约；
   - `Modules.Frameworks.Frame.Capture`：采集策略、退休队列、签名差分。
   问题在于**宿主没有退干净**，而非“缺少框架”。
4. 正确方向不是新建一套大框架，而是：
   - 把宿主里的通用段落收口到既有内核；
   - 把 WinForms 专属能力收敛为窄端口；
   - 用端口断开 `Refresh ↔ Present ↔ Backdrop` 三个静态环；
   - 保留静态门面，避免 27 个调用点大爆炸式改动。

一句话：**先收口通用机制，再断依赖环，最后把两个静态宿主降为“装配器 + 门面”。**

---

## 1. 分析范围与依据

### 1.1 分层规则（已有）

`SurfaceHosting.csproj` 明确声明：

- 层 3，与 `Strategy.Refresh` 同层；
- 零 `Control/Form/Timer`；
- 窗口能力经端口注入；
- 唯一帧生产者是 `SurfaceFrameComposer`。

`Share.SurfacePaint.csproj` 明确声明：

- 层 2，载体无关；
- 只吃 `Graphics/Bitmap/Image/Rectangle(F)/已解析材质/令牌`；
- 禁 `Control/Form/Timer/消息循环`；
- 宿主能力一律经 Hosting 端口注入；
- 像素算法逐位稳定。

`FrontEndDriven.csproj` 是 WinForms 载体与组合根，负责装配，不应承载通用算法。

### 1.2 当前实现的客观事实

- `SurfaceRefreshHost`：3533 行，`internal sealed class`，无 `#region`；静态 `ConditionalWeakTable<Form, SurfaceRefreshHost>` 作为窗口宿主注册表（`SurfaceRefreshHost.cs:59`）。
- `SurfaceWindowBackdropSource`：908 行，`internal static class`；静态 `ConditionalWeakTable<Form, CaptureState>` 作为逐窗缓存（`SurfaceWindowBackdropSource.cs:72`）。
- `SurfaceRefreshHost` 的静态成员被 27 个文件直接调用，包括 `SkinDecorator`、`SurfacePresentHost`、`LayoutProjector`、`WinFormsPointerSource`、`TextInput*`、`SurfaceLeafFace`、`SurfaceHostCompositor` 等。
- `SurfaceRefreshHost` 与 `SurfaceWindowBackdropSource` 互相直接调用，`SurfaceRefreshHost` 与 `SurfacePresentHost` 也互相直接调用。

---

## 2. 现状事实：职责清单

### 2.1 SurfaceRefreshHost 的职责分布

| 行段 | 职责 | 性质 | 应归属 |
|---|---|---|---|
| 57–183 | 静态 `Hosts` 注册表、逐窗状态、帧推进协议字段 | 生命周期 + 服务定位 | 载体门面 + 层 3 |
| 184–312 | `AdvanceFrame` / `EmitAdvance` / `RequestFrameAdvance` | 帧推进驱动 | 层 3（协议已在 Share） |
| 314–452 | 周期帧账、阶段账、健康明细 | 遥测投影 | 层 3 |
| 455–736 | 静态计数器、`ResetCaptureCounters` | 诊断状态 | 载体或层 3 |
| 738–835 | `HealthDeclarations` 手工声明表 | 健康快照 | 载体 |
| 843–913 | 构造、窗口几何事件、DIP 换算 | 窗口装配 | 载体 |
| 915–1260 | `EnsureFor` / `Defer` / 延迟重试 / `Ensure` | 静态启动与注册 | 载体 |
| 1262–1384 | 探针帧、`LookupSnapshot`、绘制代次/顺序记账 | 快照读侧 | 层 3 |
| 1386–1690 | 呈现模型迁移、就绪/停滞判据 | 呈现运行时 | 层 3 |
| 1692–1810 | 脏源标脏、投影回声合并 | 事件路由 | 载体 |
| 1812–1891 | `Attach` / 回滚 / `Detach` | 装配壳 | 载体（复用 Carrier） |
| 1893–2191 | 指针发布、合并、命中卡统计 | 指针呈现 | 载体 |
| 2193–2358 | Kick 单飞、车道提交、消息泵回退 | 拍驱动 | 层 3 |
| 2360–2415 | `PushOnceAsync` 一拍入口 | 拍编排 | 层 3 |
| 2417–2812 | 全部证据行发射 | 日志投影 | 层 3 |
| 2814–2867 | 收口副作用 | 生命周期 | 载体 |
| 2869–3210 | `CaptureInput` / `SettleCapture` / 封送结算 | 采集拍 | 层 3 |
| 3212–3454 | `Deliver` / 单帧单代 / 增量失效 / 落笔盒 | 交付 | 层 3 |
| 3456–3531 | 端口适配、证据 Sink | 适配 | 载体 |

结论：一个类同时是注册表、装配器、调度器、采集器、交付器、遥测器、呈现状态机、指针发布器。

### 2.2 SurfaceWindowBackdropSource 的职责分布

| 行段 | 职责 | 性质 | 应归属 |
|---|---|---|---|
| 51–99 | 策略、可产来源、逐窗体状态、帧版本、重入闸 | 静态服务 | 载体门面 |
| 98–177 | 入口、`Reset`、内容版本通知、年龄、`Current` | 生命周期 | 载体门面 |
| 197–217 | 几何契约 | 已委托 `SurfaceLocMath` | 保持 |
| 219–441 | `DriveCore`：缓存键 → 合成 → 分类 → 存帧 | 生产内核 | 层 2 |
| 443–537 | 页场解析、失败帧、退休队列 | 生产内核 | 层 2 + 载体 |
| 543–614 | 跨步采样、差分/细节统计 | 像素算法 | 层 2 / 层 1 |
| 616–627 | 像素差 | 像素算法 | 层 2 / 层 1 |
| 628–773 | 控件树 `WM_PRINT` 落笔 | **WinForms 专属** | 载体 |
| 792–859 | 稀疏签名、FNV 哈希 | 像素算法 | 层 2 / 层 1 |
| 861–907 | 缓存槽与窗口状态 | 缓存状态 | 层 2 |

结论：缓存、采样、签名、分类、退休是可通用化的；`WM_PRINT` 与 `Form` 访问是载体专属的。

---

## 3. 根因判断

### 3.1 静态服务定位造成高扇入

`SurfaceRefreshHost` 以静态 `Hosts` 为中心，被 27 个文件直接调用：

- `Hosts` 定义：`SurfaceRefreshHost.cs:59`
- 快照读取入口：`SurfaceRefreshHost.cs:1306`
- 直接调用点示例：
  - `Skin/SkinDecorator.Paint.cs:458`
  - `Ports/WinFormsPointerSource.cs:242`
  - `Projector/LayoutProjector.cs:640`
  - `Present/SurfacePresentHost.cs:252`

静态门面本身不是问题；问题是门面背后仍放着全部机制。拆任何一段都会牵动大量调用点，因此必须先稳定门面、再迁移实现。

### 3.2 Refresh / Present / Backdrop 三个静态环

**环 1：Backdrop → Refresh**

- `SurfaceWindowBackdropSource.cs:455` 直接调用 `SurfaceRefreshHost.LookupSnapshot(form)`。

**环 2：Refresh → Backdrop**

- `SurfaceRefreshHost.cs:903` 窗口几何变化通知背板；
- `SurfaceRefreshHost.cs:1713` 控件几何变化通知背板；
- `SurfaceRefreshHost.cs:1769` 投影收口通知背板；
- `SurfaceRefreshHost.cs:1791` 主题变化通知背板；
- `SurfaceRefreshHost.cs:2900` 采集复用时读取背板事实；
- `SurfaceRefreshHost.cs:3080` 证据行读取背板年龄。

**环 3：Refresh ↔ Present**

- `SurfaceRefreshHost.cs:1850` 调用 `SurfacePresentHost.Attach`；
- `SurfaceRefreshHost.cs:3273` 调用 `SurfacePresentHost.RequestPresent`；
- `SurfacePresentHost.cs:252` 反向调用 `SurfaceRefreshHost.ComposedWindow`；
- `SurfacePresentHost.cs:560` 反向调用 `SurfaceRefreshHost.ObservePresent`。

三个方向的静态环让“唯一 producer”“唯一写点”只能靠注释约定，无法靠依赖方向保证。

### 3.3 通用机制仍留在 WinForms 载体

以下机制与 WinForms 无关，却仍在宿主内：

- **采集封送结算**：`CaptureInput` + `SettleCapture` + `CaptureSettleFact`（2869–3210）。
  `BoundMarshalProtocol` 已外提，但“完成 / 沿用 / 放弃 + 计数 + 连续段 + 健康面”的结算仍在宿主。
- **交付内核**：`Deliver`（3212–3351）包含代际门、指纹去重、单帧单代、增量失效几何。
- **证据写手**：2417–2812 的 `Emit*` 只消费 `RefreshCycleResult` / `FrameBeatReport` / 渲染器读数。
- **拍驱动**：`Kick` / `SubmitKickAsync` / `KickAsync`（2241–2358）。
  `WindowRefreshCarrier` 与 `SingleFlightPump` 已存在。
- **呈现模型运行时**：`ObservePresentCore`（1544–1657）是纯状态机推进 + 计数。

### 3.4 背板生产重复了既有内核

`SurfaceWindowBackdropSource` 自己实现了：

- 跨步与采样点：`StrideOf` / `SampleCount`（544–552）；
  已有 `Modules/Frameworks/Frame/Capture/SignatureDiff.cs` 的 `StrideFor` / `SampleCount` / `Sample`。
- 稀疏采样差分：`SampleBackdrop`（562–614）；
  可拆成 `SignatureDiff.Sample` + `CountDifferences` + 细节对统计。
- 64 位内容哈希：`ComputeSignature`（812–848）；
  仓库已有 `Plate/Mathematics/Core/ContentSignature.cs` 等 FNV 单源。
- 退休代数：已正确复用 `RetirementQueue` 与 `CapturePassPolicy`。
- 内容分类：已正确复用 `SurfaceBackdropContentClassifier`。

结论：**部分已收口，采样/签名/缓存键仍未收口。**

### 3.5 静态计数 + 实例状态造成“第二账”风险

宿主同时维护：

- 静态计数：`_captureMarshals`、`_captureTimeouts`、`_captureCount`、`_pushes`、`_unchanged` 等（602–736）；
- 实例状态：`_tickMarshal`、`_tickCapturedCards`、`_captureTimeoutStreak`、`_lastPointerHitCards` 等（1893–1959、2367–2372）。

注释中反复强调“唯一写点”，说明历史上已经出现过同一事实多处写入。继续在 3533 行内加功能，会继续制造第二账。

### 3.6 控制树采集与像素生产耦合

`PaintControlTree` / `PaintControl`（628–773）是 `WM_PRINT` 驱动的 WinForms 控件树遍历，属于载体能力；但它和生产缓存、失败帧、内容分类写在同一个静态类里。

通用框架应表达为“背板内容层来源 + 载体绘制回调”，而不是把 `SendMessage` 留在像素生产内核。

---

## 4. 目标模块结构

依赖方向必须保持：

```text
FrontEndDriven（层 4，WinForms 适配）
        ↓ 端口注入
Strategy.SurfaceHosting（层 3，零 Control/Form）
        ↓
Share.SurfacePaint.Hosting（层 2）
        ↓
Modules.Frameworks.Frame.Capture（层 1）
```

```text
FrontEndDriven（层 4，WinForms 适配）
  SurfaceRefreshHost                  ← 静态门面，只转发
  SurfaceWindowFrameHost              ← 每窗装配器（per-Form）
  SurfaceHostRegistry                 ← EnsureFor/Defer/OnIdle/Ensure/Detach
  WinFormsCapturePort                 ← InvokeRequired/BeginInvoke/EndInvoke/SkinDecorator
  WinFormsDeliveryPort                ← Invalidate/InvalidateCards/RequestPresent
  WinFormsPointerPresenter            ← 指针合并、发布、命中卡
  WinFormsBackdropSource              ← 页场解析 + WM_PRINT 控件树 + 重入闸
        │
        ▼
Strategy.SurfaceHosting（层 3，零 Control/Form）
  SurfaceHostBeatDriver               ← Kick/车道/单飞循环（复用 WindowRefreshCarrier）
  SurfaceCaptureBeat                  ← 采集封送结算
  SurfaceFrameDelivery                ← 代际门/指纹/单帧单代/增量失效几何
  SurfaceFrameEvidenceWriter          ← 全部 Emit* 投影
  SurfacePresentModelRuntime          ← ObservePresent 状态机运行时
  SurfaceSnapshotHub                  ← Lookup/探针/绘制代次与顺序
        │
        ▼
Share.SurfacePaint.Hosting（层 2）
  BackdropFrameProducer               ← 缓存键/内容版本/退休/分类/建帧
  BackdropContentSource               ← 页底色/页场/层绘制端口
  BackdropContentSampling             ← 采样差分（复用 SignatureDiff）
        │
        ▼
Modules.Frameworks.Frame.Capture（层 1）
  CapturePassPolicy / RetirementQueue / SignatureDiff / ContentSignature
```

### 4.1 设计约束

- 不新增注册层、守卫层。
- 不使用“正式逃逸通道”。
- 不引入第二份声明表或第二套计数账本。
- 静态门面保留，但只做转发。
- 通用件只依赖既有内核，不复制实现。

---

## 5. 拆分清单

### 5.1 SurfaceRefreshHost 拆成协作件

| 目标模块 | 从当前文件迁出 | 归属 |
|---|---|---|
| `SurfaceHostRegistry` | 915–1260、2814–2824 的注册/延迟重试/`Detach` 注册摘除 | FrontEndDriven |
| `SurfaceWindowFrameHost` | 843–913、1812–1891、2826–2867 的构造/装配/收口；持有各协作件 | FrontEndDriven |
| `SurfaceHostBeatDriver` | 2241–2358、2360–2415 的 kick/lane/tick 循环 | Strategy.SurfaceHosting |
| `SurfaceCaptureBeat` | 2869–3210 的 `CaptureInput`/`SettleCapture`/`CaptureSettleFact` | Strategy.SurfaceHosting |
| `SurfaceFrameDelivery` | 3212–3454 的 `Deliver`/`ClosePaintCycle`/`PaintedPixels`/`OverlapPairs`/`IsDeclaredSubsequence` | Strategy.SurfaceHosting |
| `SurfaceFrameEvidenceWriter` | 2417–2812 的 `Emit*` 与 `DescribeTrigger*` | Strategy.SurfaceHosting |
| `SurfacePresentModelRuntime` | 1386–1690 的呈现模型运行时与 `PresentAttemptPhase` | Strategy.SurfaceHosting |
| `SurfaceSnapshotHub` | 1262–1384、1696–1810 的快照读侧/探针/绘制记账 | Strategy.SurfaceHosting |
| `WinFormsPointerPresenter` | 1893–2191 的指针发布与命中统计 | FrontEndDriven |
| `SurfaceHostHealth` | 455–835 的健康声明与计数器投影 | FrontEndDriven（事实源仍在载体） |

拆分后 `SurfaceRefreshHost` 保留：

- 静态门面；
- `EnsureFor` 入口；
- `Ensure` / `Attach` 组装；
- 少量转发方法。

目标规模：300–400 行。

### 5.2 SurfaceWindowBackdropSource 拆成协作件

| 目标模块 | 从当前文件迁出 | 归属 |
|---|---|---|
| `BackdropFrameProducer` | 98–441 的缓存键、内容版本、重建分支、分类、失败帧、退休 | Share.SurfacePaint.Hosting |
| `BackdropContentSampling` | 543–627 的跨步/差分/细节统计 | Share.SurfacePaint.Hosting（复用 `SignatureDiff`） |
| `WinFormsBackdropSource` | 443–537 的页场解析、628–773 的 `WM_PRINT` 控件树、重入闸 | FrontEndDriven |
| `SurfaceWindowBackdropSource` | 仅保留静态门面：`CaptureContentLayer` / `Current` / `NotifyContentChanged` / `LastAgeMs` / `ProducibleSources` / `FrameGeometry` | FrontEndDriven |

拆分后 `SurfaceWindowBackdropSource` 目标规模：150–200 行。

---

## 6. 通用框架提取清单

原则：**只补真正缺失的通用件，不重复造已有能力。**

### 6.1 新增：`BackdropFrameProducer`（层 2）

职责：把“窗口背景层”变成 `SurfaceTextureFrame`，并负责缓存键、内容分类、退休、失败态。

```csharp
public interface IBackdropContentSource
{
    Color PageBaseColor { get; }
    Bitmap? PageField { get; }

    // 载体绘制：页场之上、玻璃面之下的非玻璃层（WinForms 用 WM_PRINT）
    void PaintLayers(Graphics canvas, Rectangle viewportPx);
}
```

`BackdropFrameProducer` 只依赖：

- `Graphics` / `Bitmap`；
- `CapturePassPolicy`；
- `RetirementQueue`；
- `SurfaceBackdropContentClassifier`；
- `SurfaceTextureFrame`。

不引用 `Form` / `Control`。

缓存键保持当前四元组：

```text
尺寸 + DPI + 屏幕原点 + 内容版本 + 页场签名 + 来源
```

其中“页场签名”由通用采样算出，不再由载体自己实现 FNV。

### 6.2 新增：`SurfaceCaptureBeat`（层 3）

职责：封装“一次采集尝试”的三种结算（完成 / 沿用 / 放弃），以及计数、连续段、健康面、证据事实。

```csharp
public interface ISurfaceCapturePort
{
    bool RequireMarshal { get; }
    SurfaceCaptureAttempt CaptureOnUi();
    void BeginInvokeOnUi(Action action);
    void EndInvokeOnUi(IAsyncResult ar);
    SurfaceCaptureAbsence? WindowAbsence { get; }
    SurfaceFrameInput? LastUsableInput { get; }
}
```

迁出后：

- `CaptureSettlement` / `CaptureSettleFact` 不再是宿主私有投影，而是内核公开事实类型；
- 宿主只提供 `InvokeRequired` / `BeginInvoke` / `EndInvoke` 与 `SkinDecorator.CaptureAttempt`。

### 6.3 新增：`SurfaceFrameDelivery`（层 3）

职责：代际门、指纹去重、单帧单代、增量失效矩形、落笔盒统计。

```csharp
public interface ISurfaceFrameInvalidationPort
{
    void InvalidateAll(object target);
    void InvalidateRegion(object target, Rectangle region);
    void InvalidateCards(object target, IReadOnlyList<string> keys);
    void RequestPresent(object target);
}
```

其中“落笔盒 = 卡矩形像素 ⊕ 面位图尺寸 ⊕ 1px”直接复用：

- `SurfaceRasterSpace`；
- `SurfaceFaceGeometry.OuterBoundsOfFace`。

这部分不应留在宿主。

### 6.4 已有件：不要重复造

| 已有件 | 当前被谁使用 | 结论 |
|---|---|---|
| `Strategy/SurfaceHosting/SingleFlightPump.cs` | 宿主 Kick | 保留，作为拍驱动唯一账本 |
| `Strategy/SurfaceHosting/Carrier/WindowRefreshCarrier.cs` | 宿主装配/踢拍 | 保留，不再维护第二套装配闸 |
| `Strategy/SurfaceHosting/BoundMarshalProtocol.cs` | `CaptureInput` | 保留，结算内核只消费结果 |
| `Share/SurfacePaint/Hosting/SurfaceFrameAdvanceProtocol.cs` | 宿主推进 | 保留，宿主只负责延迟与投递 |
| `Strategy/SurfaceHosting/Evidence/WindowEvidenceEmitter.cs` | 全部证据行 | 保留，证据写手只做模板投影 |
| `Strategy/SurfaceHosting/Metrics/FrameBeatReport.cs` | timing/health | 保留，禁止在证据写手重算 |
| `Strategy/SurfaceHosting/Caching/KeyedChangeCache.cs` | 卡片脏集 | 保留 |
| `Share/SurfacePaint/Hosting/StorePresent/SurfaceFrameStore.cs` | 快照存储 | 保留 |
| `Share/SurfacePaint/Hosting/Backdrop/SurfaceBackdropFieldContract.cs` | 来源选择 | 保留，`producible` 能力集已支持 |
| `Modules/Frameworks/Frame/Capture/SignatureDiff.cs` | 背板采样 | 应替换背板自写的 `StrideOf/SampleCount` |
| `Modules/Frameworks/Frame/Capture/RetirementQueue.cs` | 背板退休 | 已正确使用，保持 |

---

## 7. 依赖反转：断开三个静态环

### 7.1 环 1：Backdrop → Refresh

当前 `ResolvePageField` 直接调 `SurfaceRefreshHost.LookupSnapshot`。

改为：

- `WinFormsBackdropSource` 构造时接收 `Func<Bitmap?>` 或 `IPageFieldSource`；
- 该端口由 `SurfaceWindowFrameHost` 在装配时注入；
- `BackdropFrameProducer` 完全不认识 `SurfaceRefreshHost`。

### 7.2 环 2：Refresh → Backdrop

宿主不再直接调 `SurfaceWindowBackdropSource.NotifyContentChanged`，而是持有端口：

```csharp
public interface IWindowBackdropSource
{
    IReadOnlySet<SurfaceBackdropKind> Producible { get; }
    void NotifyContentChanged();
    SurfaceTextureFrame Current();
    long LastAgeMs();
}
```

`WinFormsBackdropSource` 实现，宿主只发通知。

### 7.3 环 3：Refresh ↔ Present

`SurfacePresentModelRuntime` 上移到 Strategy 后，由逐窗上下文持有：

- `SurfacePresentHost` 通过端口取 runtime（或拿事实回调），不再静态调 `SurfaceRefreshHost.ObservePresent`；
- `SurfaceRefreshHost` 通过 `I present` 端口请求上屏，不再直接碰 `SurfacePresentHost.RequestPresent`；
- 静态门面只服务外部绘制读取，内部走 per-window 对象。

### 7.4 边界要求

- 不为此新增“注册层/守卫层”；
- 注册仍用现有 `Hosts` 与组合根；
- 只把“机制”移走，把“接线”留在装配器；
- 静态门面保号、保签名、保日志。

---

## 8. 实施顺序（分批可验证）

### B0：纯函数与采样收口（零行为变化）

- 背板 `StrideOf/SampleCount/SampleBackdrop/ComputeSignature` 迁入 `Share.SurfacePaint.Hosting.BackdropContentSampling`；
- `SampleCount` 复用 `SignatureDiff.SampleCount`；
- `StrideOf` 保留「面积开方定跨步」口径，**不交换** `SignatureDiff.StrideFor`：后者是「增量抬升直到点数不超上限」，会改变采样点与分类结果；
- 内容哈希保留既有 FNV-1a 口径（仅作缓存身份，不参与像素决策）；
- 保持采样点、阈值、像素结果逐位一致；
- 产出 `BackdropContentSampling`，宿主无感。

### B1：证据写手外提

- 把 2417–2812 的 `Emit*` 移到 `SurfaceFrameEvidenceWriter`；
- `msgId`、字段名、字段集合、折叠语义不变；
- 宿主只传 `RefreshCycleResult` / `FrameBeatReport` / 本窗事实。

### B2：采集拍与交付内核外提

- `CaptureInput/SettleCapture` → `SurfaceCaptureBeat`；
- `Deliver` → `SurfaceFrameDelivery`；
- 引入 `ISurfaceCapturePort` / `ISurfaceFrameInvalidationPort`，WinForms 实现留在载体；
- 保持恒等式：
  - `Attempts = Marshals + Timeouts`；
  - `CaptureCount = Marshal + 直采`；
  - `Served` 只随 `MarkServed` 推进。

### B3：呈现模型运行时外提

- `ObservePresentCore`、`MarkPresentAttempt`、`MarkFrameReady`、`EvaluatePresentAttempt` → Strategy；
- 用端口替代 Present 对 Refresh 的静态回调。

### B4：背板帧生产内核外提

- `DriveCore` 的缓存键/分类/退休/失败帧 → `BackdropFrameProducer`；
- `PaintControlTree` 留在 `WinFormsBackdropSource`，通过 `PaintLayers` 回调注入；
- 删除静态 `ConditionalWeakTable`，改为逐窗实例，由 `SurfaceWindowFrameHost` 持有。

### B5：注册/延迟装配外提

- `EnsureFor/Defer/OnIdle/Ensure` → `SurfaceHostRegistry`；
- `SurfaceRefreshHost` 只保留静态转发与少量入口。

每批完成后，静态字段数量、单文件行数、跨层引用数都应单调下降；任何一批出现“行为变化”即停下，不继续叠加。

---

## 9. 验收判据（必须可复算）

1. **像素等价**
   - 同一窗口、同一输入，背板帧与卡片落笔逐位一致；
   - 采样 stride、阈值、签名不变。

2. **日志等价**
   - 所有 `msgId` 不变；
   - JSON 字段集合不变；
   - `UnknownTokens.Dash` 的缺值语义不变。

3. **计数恒等式**
   - `CaptureMarshalAttemptCount = CaptureMarshalCount + CaptureTimeoutCount`
   - `CaptureCount = CaptureMarshalCount + 直采次数`
   - `KickSkipped/Executed` 只由单飞账本推进
   - `mixedGenerationFrames` 稳态为 0

4. **单帧单代**
   - `ClosePaintCycle` 的换钉与 `LookupSnapshot` 读取仍只有一个周期边界。

5. **层规则**
   - `Strategy.SurfaceHosting` / `Share.SurfacePaint` 不出现 `Control/Form/Timer`；
   - `FrontEndDriven` 不再承载采样、结算、交付几何等通用算法。

6. **扇入下降**
   - `SurfaceRefreshHost` 的静态入口数量减少但不增加；
   - 新增接口只由载体实现，不被业务层直接调用。

---

## 10. 风险与边界

1. **不要整体搬走 `SurfaceRefreshHost`**
   - 它拥有 `Form`、DPI、窗口生命周期；
   - 整体上移会违反层规则；
   - 只搬“机制”，不搬“窗口”。

2. **不要重命名或改字段**
   - 日志模板已发布，字段集合不可增删；
   - 重构必须以 `msgId + payload` 为兼容边界。

3. **不要改采样阈值**
   - `ColorDelta=6`、`SampleBudget=4096`、细节阈值等是实机调过的；
   - B0 只能替换实现，不能“顺便优化”。

4. **线程亲和不能变**
   - 采集封送、交付失效、指针发布仍必须在原来的线程边界执行；
   - 端口只做能力注入，不改变调度。

5. **不要新增注册层/守卫层**
   - 当前 `Hosts`、`WindowRefreshCarrier`、`SurfaceFrameAdvanceProtocol` 已足够；
   - 再包一层会把“唯一接线点”变成“多层转发”。

6. **背板的页场签名与内容版本要分清**
   - 签名是“像素指纹”；
   - 内容版本是“声明的内容变化”；
   - 两者都进缓存键，但写点不同，不能合并。

---

## 11. 附：职责边界速查

### 保留在 FrontEndDriven

- `Form` / `Control` 访问；
- `WM_PRINT` 控件树采集；
- `BeginInvoke` / `EndInvoke` / `Invalidate`；
- DPI 与窗口几何事件；
- 静态门面与窗口注册表；
- 健康声明的事实采集。

### 上移到 Strategy.SurfaceHosting

- 单飞拍驱动；
- 采集封送结算；
- 交付代际门与增量失效几何；
- 证据模板投影；
- 呈现模型状态机运行时；
- 快照读侧与探针。

### 上移到 Share.SurfacePaint.Hosting

- 背板缓存键与重建判据；
- 背板内容分类；
- 背板退休与失败帧；
- 采样与签名（复用层 1）。

### 留在 Modules.Frameworks.Frame.Capture

- `CapturePassPolicy`；
- `RetirementQueue`；
- `SignatureDiff`；
- `ContentSignature`。

---

## 12. 最终判断

- 当前代码不是“缺少抽象”，而是“抽象已有、宿主未退”。
- 最优路径不是重写，而是 **收口 + 退壳 + 断环**。
- 收益排序：
  1. 采样/签名去重（风险最低、立即减少两份实现）；
  2. 证据写手外提（不碰像素与线程）；
  3. 采集/交付内核外提（收益最大、需要端口）；
  4. 背板生产内核外提（断开最大静态环）；
  5. 注册/延迟装配外提（最后收尾）。
- 完成标准不是“文件变短”，而是：**通用机制只在一层实现，静态门面只做转发，像素与日志契约逐位保持。**

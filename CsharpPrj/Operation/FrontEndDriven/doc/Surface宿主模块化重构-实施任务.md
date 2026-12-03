# Surface 宿主模块化重构 · 实施任务（B1–B5）

> 规格来源：`Surface宿主模块化重构与通用框架提取-分析.md`（下称“分析文档”）第 5、6、7、8 节。
> 本文只把分析文档落实为**可逐批执行、可逐批验收**的任务清单，不改变其结论。
> 编辑期约束：不构建、不运行、不启动、不写 git；每批独立汇报；不改 msgId / 字段集合 / 像素结果 / 线程亲和。

---

## 1. 当前状态

| 批次 | 内容 | 状态 |
|---|---|---|
| B0 | 背板采样/签名收口到 `Share.SurfacePaint.Hosting.Backdrop.BackdropContentSampling` | 已完成 |
| B1 | 证据写手外提 `SurfaceFrameEvidenceWriter` | 已完成 |
| B2 | 采集拍与交付内核外提 `SurfaceCaptureBeat` / `SurfaceFrameDelivery` | 已完成 |
| B3 | 呈现模型运行时外提 `SurfacePresentModelRuntime` | 已完成 |
| B4 | 背板帧生产内核外提 `BackdropFrameProducer` | 已完成 |
| B5 | 注册/延迟装配外提 `SurfaceHostRegistry` | 已完成 |

B0 实现事实（供后续批次依赖）：
- `BackdropContentSampling.cs` 已提供跨步、采样计数、差分细节与 FNV 签名；
- `SurfaceWindowBackdropSource` 已删除私有 `StrideOf/SampleCount/SampleBackdrop/PixelDelta/SignatureOf/ComputeSignature/SignatureBox`，改为委托；
- `StrideOf` 保留“面积开方定跨步”口径，哈希保留原 FNV，不交换 `SignatureDiff.StrideFor`。

---

## 2. B1：证据写手外提（本批先执行）

### 2.1 目标

把 `SurfaceRefreshHost` 中 2417–2812 段的证据投影移入层 3，宿主只传事实。

### 2.2 新增文件

`Strategy/SurfaceHosting/Evidence/SurfaceFrameEvidenceWriter.cs`（命名空间 `Strategy.SurfaceHosting.Evidence`）

职责：
- 持有 `WindowEvidenceEmitter` 与全部 `EvidenceDeclaration`；
- 投影 `frame.pipeline.timing`、`frame.pipeline.health`、`frame.pipeline.phases`、
  `frame.pipeline.capture.wait`、`frame.pipeline.compose.thread`、`surface.log.suppressed` 的折叠账；
- 维护只属于“上次已落盘”的增量基线（指针发布、迟到交付、迟到丢弃、折叠账时间戳）；
- 维护本窗脏源标签与指针命中事实（`DescribeTrigger` / `DescribeTriggerKind` 的唯一读取点）。

不引用任何 `Control/Form/Timer`；不引用 `FrontEndDrivenLog`（日志出口仍由载体 `IEvidenceSink` 注入）。

### 2.3 迁移成员（逐项）

从 `SurfaceRefreshHost.cs` 迁出到 `SurfaceFrameEvidenceWriter`：

| 成员 | 现位置 | 处理 |
|---|---|---|
| `_timingEvidence` 等 10 个声明字段与构造期 `Declare` | 479–488、864–873 | 移入写手构造 |
| `EmitCycleEvidence` | 2434–2516 | 公开方法 `EmitCycle(...)` |
| `ShouldEmitHealthRow` | 2524–2527 | 私有静态 |
| `EmitCycleTimingRow` | 2534–2555 | 私有 |
| `EmitCycleHealthRow` | 2566–2612 | 私有 |
| `Measurement` / `Milliseconds` / `OutcomeCode` / `TakeDelta` | 2615–2644 | 私有静态 |
| `EmitCollapseAccount` | 2652–2666 | 公开方法 |
| `EmitPhaseAccount` | 2675–2713 | 公开方法 |
| `EmitCaptureWaitEvidence` | 2720–2738 | 公开方法 |
| `EmitComposeThreadEvidence` | 2748–2768 | 公开方法 |
| `DescribeTrigger` / `DescribeTriggerKind` | 2778–2817 | 私有 |
| `_lastEmittedPointerPublishes` / `_lastEmittedLateDelivered` / `_lastEmittedLateDropped` | 1927–1929 | 移入写手 |
| `_lastCollapseAccountMs` | 846 | 移入写手 |
| `_dirtyReason` / `_lastPointerHitCards` / `_lastPointerDirtyCards` | 555、1903–1904 | 移入写手，宿主经 `NoteDirty` / `NotePointerHits` 写入 |

### 2.4 写手公开 API（签名固定）

```csharp
public sealed class SurfaceFrameEvidenceWriter
{
    public SurfaceFrameEvidenceWriter(
        string windowId,
        WindowEvidenceEmitter evidence,
        SurfaceFrameRefreshRenderer renderer,
        Func<long> globalSuppressed);          // LogCollapser 取走并清零，由载体注入

    public void NoteDirty(string reason);
    public void NotePointerHits(int hitCards, int dirtyCards);
    public void ResetDeltas();                  // Attach 时把增量基线对齐到当前值（语义同 1867–1871）

    public bool EmitCycle(
        RefreshCycleResult result,
        FrameIdentity identity,
        long cycleStarted,
        bool rendered,
        bool gatherLate,
        SurfaceFrameEvidenceFacts facts);

    public void EmitComposeThread(FrameIdentity identity, bool rendered);
    public void EmitCaptureWait(FrameIdentity identity, CaptureMarshalSample tickMarshal);
    public void EmitPhaseAccount(FrameIdentity identity);
    public void EmitCollapseAccount();
}
```

`SurfaceFrameEvidenceFacts`（同文件 `readonly record struct`，只装宿主事实，不含判定）：

```csharp
public readonly record struct SurfaceFrameEvidenceFacts(
    int? TickCapturedCards,
    long PointerPublishCount,
    long LateGatherBeats,
    long LateGatherDelivered,
    long CaptureMarshalCount,
    int UiThreadId);
```

### 2.5 宿主侧改动

`SurfaceRefreshHost.cs`：
- 新增字段 `_evidenceWriter`，在构造（`864` 段附近）创建；
- 删除上表字段与方法；
- `PushOnceAsync`（2365–2420）改为：
  - `_evidenceWriter.NoteDirty(...)` 由各 `MarkDirty` 写点调用；
  - `EmitCollapseAccount()` → `_evidenceWriter.EmitCollapseAccount()`；
  - `EmitCycleEvidence(...)` → `_evidenceWriter.EmitCycle(...)`；
  - `EmitComposeThreadEvidence` / `EmitCaptureWaitEvidence` / `EmitPhaseAccount` → 写手方法；
- `Attach` 中基线初始化（1867–1871）改为 `_evidenceWriter.ResetDeltas()`；
- 指针命中写点（2098–2123）改为 `_evidenceWriter.NotePointerHits(...)`。

### 2.6 B1 验收（静态可查）

1. `frame.*` 与 `surface.*` 的 msgId、字段名、字段集合逐字不变；
2. `UnknownTokens.Dash` 的缺值语义不变；
3. `SurfaceFrameEvidenceWriter` 不出现 `using System.Windows.Forms`、`Form`、`Control`、`Timer`；
4. `SurfaceRefreshHost` 行数单调下降（预期 −350 行左右）；
5. 原静态门面与公开签名不变。

---

## 3. B2：采集拍与交付内核外提

新增（层 3）：
- `Strategy/SurfaceHosting/SurfaceCaptureBeat.cs`
- `Strategy/SurfaceHosting/SurfaceFrameDelivery.cs`
- 端口：`ISurfaceCapturePort`、`ISurfaceFrameInvalidationPort`（载体实现）。

迁移：
- `CaptureInput` / `SettleCapture` / `CaptureSettlement` / `CaptureSettleFact`（2874–3215）→ `SurfaceCaptureBeat`；
- `Deliver` / `ClosePaintCycle` / `PaintedPixels` / `OverlapPairs` / `IsDeclaredSubsequence`（3217–3456）→ `SurfaceFrameDelivery`；
- 宿主只保留端口实现：`InvokeRequired/BeginInvoke/EndInvoke`、`Invalidate/InvalidateCards/RequestPresent`。

恒等式（必须保持）：
- `CaptureMarshalAttemptCount = CaptureMarshalCount + CaptureTimeoutCount`
- `CaptureCount = CaptureMarshalCount + 直采次数`
- `Served` 只随 `MarkServed` 推进

---

## 4. B3：呈现模型运行时外提

新增（层 3）：`Strategy/SurfaceHosting/SurfacePresentModelRuntime.cs`

迁移 `SurfaceRefreshHost` 1386–1690：
- `ObservePresent` / `ObservePresentCore` / `MarkPresentAttempt` / `MarkFrameReady` / `EvaluatePresentAttempt` / `PresentAttemptPhase`；
- 以 `IPresentModelFacts` 端口替代 `SurfacePresentHost` 对 `SurfaceRefreshHost` 的静态回调；
- `SurfacePresentHost` 只通过端口回报事实，宿主保留静态门面转发。

---

## 5. B4：背板帧生产内核外提

新增（层 2）：`Share/SurfacePaint/Hosting/Backdrop/BackdropFrameProducer.cs`

迁移 `SurfaceWindowBackdropSource`：
- `DriveCore` 的缓存键 / 内容版本 / 分类 / 失败帧 / 退休 → `BackdropFrameProducer`；
- `PaintControlTree` / `PaintControl` / `WM_PRINT` 留在 `WinFormsBackdropSource`，经 `PaintLayers` 回调注入；
- 删除静态 `States` 表，改为逐窗实例，由 `SurfaceWindowFrameHost` 持有；
- `SurfaceWindowBackdropSource` 只保留静态门面（`CaptureContentLayer` / `Current` / `NotifyContentChanged` / `LastAgeMs` / `ProducibleSources` / `FrameGeometry`）。

---

## 6. B5：注册/延迟装配外提

新增（载体层）：`SurfaceHostRegistry`

迁移 `EnsureFor` / `Defer` / `OnIdle` / `Ensure` / `Detach` 的注册摘除（915–1260、2814–2824）；
`SurfaceRefreshHost` 只保留静态转发与 `EnsureFor` 入口。

---

## 7. 批次执行规则

1. 严格按 B1 → B2 → B3 → B4 → B5；
2. 每批只做该批清单，不顺手优化、不改阈值、不改日志字段；
3. 每批结束汇报：改了哪些文件、迁移了哪些成员、行数变化、契约保持点；
4. 出现任何行为差异判断即停止该批并回报，不叠加下一批。

---

## 8. 完成记录

- [x] B1 证据写手外提：新增 `Strategy/SurfaceHosting/Evidence/SurfaceFrameEvidenceWriter.cs`；`SurfaceRefreshHost` 删除全部 `Emit*` 模板投影与实现。
- [x] B2 采集拍/交付内核外提：新增 `Strategy/SurfaceHosting/SurfaceCaptureBeat.cs`、`SurfaceFrameDelivery.cs`；宿主保留 `WinFormsCapturePort` / `WinFormsDeliveryPort` 两个窄端口实现。
- [x] B3 呈现模型运行时外提：新增 `Strategy/SurfaceHosting/SurfacePresentModelRuntime.cs`；宿主只转发 `MarkPresentAttempt` / `MarkFrameReady` / `ObservePresentCore`。
- [x] B4 背板生产内核外提：新增 `Share/.../Backdrop/BackdropFrameProducer.cs` 与 `Present/WinFormsBackdropSource.cs`；`SurfaceWindowBackdropSource` 降为静态门面。
- [x] B5 注册/延迟装配外提：新增 `Refresh/SurfaceHostRegistry.cs`；`EnsureFor` / `Defer` / `OnIdle` 与重试上限迁出宿主。


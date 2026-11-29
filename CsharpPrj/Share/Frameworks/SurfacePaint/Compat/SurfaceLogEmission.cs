#nullable enable

using System;
using System.Collections.Generic;

namespace Share.SurfacePaint.Compat;

/// <summary>「必发」类别的一条声明：键 + 每拍行数上限（<see cref="SurfaceLogEmission.EveryBeatBudgets"/> 的元素）。</summary>
/// <param name="MessageId">受控键（与 <see cref="SurfaceLogEmission.Key"/> 的前缀一致）。</param>
/// <param name="MaxRowsPerBeat">每拍最多落盘行数；超出部分折叠并回填到 surface.log.suppressed（不丢发生量）。</param>
public readonly record struct EveryBeatBudget(string MessageId, int MaxRowsPerBeat);

/// <summary>「窗口合并」类别的一条声明：键 + 窗口（<see cref="SurfaceLogEmission.WindowBudgets"/> 的元素）。</summary>
/// <param name="MessageId">受控键。</param>
/// <param name="WindowMs">窗口毫秒（窗口内最多 1 行；被折叠的条数回填 surface.log.suppressed）。</param>
public readonly record struct WindowBudget(string MessageId, int WindowMs);

/// <summary>
/// 「状态变化必发」类别的一条声明：键 + 兜底窗口 + 首发必发条数
/// （<see cref="SurfaceLogEmission.StateChangeBudgets"/> 的元素）。
/// </summary>
/// <param name="MessageId">受控键。</param>
/// <param name="WindowMs">状态未变时的兜底窗口（窗口内最多 1 行）。</param>
/// <param name="FirstN">启动期前 N 次调用无条件必发（0 = 无首发段；启动证据不抽样）。</param>
/// <param name="MinIntervalMs">
/// 状态**变化**时也必须守住的最小间隔（0 = 变化即发）。
/// <para>为什么需要它：帧驱动的事实里，同一拍内「状态」会随脏源类别来回跳（pointer ↔ pointer-state ↔
/// paint-missing），状态变化分支逐帧成立 ⇒ 窗口只在「未变」时生效，闸退化为直通（本份启动日志
/// <c>frame.pipeline.timing</c> 132 行 ≈ 全部行数的 33%）。最小间隔把「变化」也收进同一个窗口，
/// 被折叠的变化仍计入抑制数（不丢发生量）。</para>
/// </param>
public readonly record struct StateChangeBudget(string MessageId, int WindowMs, int FirstN = 0, int MinIntervalMs = 0);

/// <summary>
/// 「首发或过阈必发」类别的一条声明：首发 N 条与越过阈值的样本都不许抽样，其余按窗口合并
/// （<see cref="SurfaceLogEmission.ThresholdBudgets"/> 的元素）。
/// </summary>
/// <param name="MessageId">受控键。</param>
/// <param name="FirstN">启动期前 N 次调用无条件必发（0 = 无首发段）。</param>
/// <param name="Threshold">判定阈值；实测值 ≥ 阈值 ⇒ 本条必发（逐个，不折叠）。</param>
/// <param name="WindowMs">既非首发也非过阈时的兜底窗口。</param>
public readonly record struct ThresholdBudget(string MessageId, int FirstN, double Threshold, int WindowMs);

/// <summary>
/// 「形状签名」类别的一条声明：键 + 兜底心跳 + 首发必发条数
/// （<see cref="SurfaceLogEmission.ShapeBudgets"/> 的元素）。
/// <para>与 <see cref="StateChangeBudget"/> 的区别是**判据输入的语义**：本类要求调用点提交
/// 只含结构事实的签名（集合成员 / 身份 / 分支码），不得含测量值（毫秒、代次、条数、帧号）；
/// 未变时不按秒复述，只按 <paramref name="HeartbeatMs"/> 留一条「仍在」的证据。</para>
/// </summary>
/// <param name="MessageId">受控键。</param>
/// <param name="HeartbeatMs">形状未变时的兜底心跳（毫秒；≤0 ⇒ 纯「形状变化才发」，无兜底）。</param>
/// <param name="FirstN">启动期前 N 次调用无条件必发（0 = 无首发段；启动证据不抽样）。</param>
/// <param name="MinIntervalMs">
/// 形状**变化**时也必须守住的最小间隔（0 = 变化即发）。
/// <para>为什么需要它：帧驱动事实的「形状」会在两三个分支码之间逐拍来回跳（如呈现链路
/// <c>empty-no-snapshot ↔ composed ↔ not-requested</c>），变化分支逐拍成立 ⇒ 心跳只在「未变」时生效，
/// 闸退化为直通。最小间隔把「变化」也收进同一窗口，被折叠的变化仍计入抑制数（不丢发生量）。</para>
/// </param>
public readonly record struct ShapeBudget(string MessageId, int HeartbeatMs, int FirstN = 0, int MinIntervalMs = 0);

/// <summary>
/// 表面链路限频窗口的**唯一出处**：窗口差异只在此声明，发射点不得再自带毫秒常量。
/// <para>执行体是 <see cref="Common.Diagnostics.LogEmissionGate"/>（限频/去重的单一实现）；
/// 本类只负责「哪个事实用哪个窗口、键怎么拼」，让窗口值集中可复算、抑制条数可回填。</para>
/// </summary>
public static class SurfaceLogEmission
{
    /// <summary>
    /// 帧拍状态判定键，**与主行同键**：折叠账的 <c>source</c> 必须能对上它压的那条主行，
    /// 否则「压了多少」永远无法与「发了什么」关联。
    /// </summary>
    public const string FrameTimingKey = "frame.pipeline.timing";

    /// <summary>指针成员合并的受控键（事件驱动合并，不是日志；合并数由独立 Debug 键 surface.pointer.coalesce 承载）。</summary>
    public const string PointerCoalesceKey = "surface.pointer.coalesce";

    /// <summary>采集封送等待证据的受控键。</summary>
    public const string CaptureWaitKey = "frame.pipeline.capture.wait";

    /// <summary>合成线程归属证据的受控键。</summary>
    public const string ComposeThreadKey = "frame.pipeline.compose.thread";

    /// <summary>批量通道回退可见化的受控键。</summary>
    public const string BatchFallbackKey = "engine.batch.fallback";

    /// <summary>背景纹理发布汇总的受控键。</summary>
    public const string TexturePublishKey = "engine.texture.publish";

    /// <summary>单卡路径输出帧段预建失败的受控键（池容量拒绝 / 建段失败，按成因分列）。</summary>
    public const string FrameSectionFallbackKey = "engine.frame-section.fallback";

    /// <summary>段池预算变化（形状集合/卡数/淘汰）的受控键；属于「形状签名」类别（见 <see cref="ShapeBudgets"/>）。</summary>
    public const string PoolBudgetKey = "engine.pool.budget";

    /// <summary>呈现心跳（<c>surface.frame.present_tick</c>）的受控键：计数元组/分支码变化才发，其余按心跳兜底。</summary>
    public const string PresentTickKey = "surface.frame.present_tick";

    /// <summary>「帧已合成」明细行的受控键（首 3 帧 / 可见化结构变化必发，其余按 <see cref="FrameComposedHeartbeatMs"/> 兜底）。</summary>
    public const string FrameComposedKey = "surface.frame.composed";

    /// <summary>相位账低频出口的受控键（九相位「跑了 / 没跑 + 为什么」）。</summary>
    public const string PhaseAccountKey = "frame.pipeline.phases";

    /// <summary>每拍健康行（结论闸）：结论 = 结果|触发类别|失败码|交付|合成是否跑，不含测量值。</summary>
    public const string HealthKey = "frame.pipeline.health";

    /// <summary>合成分段计时行的受控键（首 3 帧 / 慢帧必发，其余按 <see cref="FrameSegmentsMs"/> 兜底）。</summary>
    public const string FrameSegmentsKey = "surface.frame.compose.segments";

    /// <summary>背板分层汇总行的受控键（签名变化才发；无窗口兜底）。</summary>
    public const string BackdropSummaryKey = "surface.backdrop.layer.summary";

    /// <summary>缓存账心跳的受控键（进程级心跳，不按窗口分桶）。</summary>
    public const string CacheBeatKey = "surface.frame.cache";

    /// <summary>光样降级（G7）的受控键：形状 = 阶段|原因码|上下文，未变按心跳留「仍在」证据。</summary>
    public const string LightDegradedKey = "SkinDiagnostics_light_sample_degraded";

    /// <summary>锚点未绑定（G7）的受控键：形状 = 原因码，主体 = viewer 实例。</summary>
    public const string AnchorUnboundKey = "surface-anchor-unbound";

    /// <summary>面降级（G7）的受控键：形状 = 档位|玻璃丢失|压平标记，主体 = 类型|族|材质。</summary>
    public const string FaceDegradedKey = "SkinDecorator_face_degraded";

    /// <summary>越过最低档（G7）的受控键：与 <see cref="FaceDegradedKey"/> 同族但结论不同（不合并）。</summary>
    public const string FaceBelowMinimumKey = "SkinDecorator_fallback_below_minimum";

    /// <summary>载体越界（G7）的受控键：形状 = 换算明细，主体 = 载体。</summary>
    public const string CarrierOutOfBoundsKey = "SkinDiagnostics_carrier_out_of_bounds";

    /// <summary>属性面归属结论（G7）的受控键：形状 = 槽|裁决|准入|档|落笔|原因|limits，主体 = 类型|族|材质。</summary>
    public const string PropertyFaceKey = "SkinDecorator_property_face";

    /// <summary>控件无法表达描边（G7）的受控键：形状 = 描边色|原因，主体 = 类型|材质。</summary>
    public const string PropertyStrokeKey = "SkinDecorator_property_stroke_unavailable";

    /// <summary>
    /// 降级类形状签名的心跳（G7 单源）：降级事实「未变」也必须可见（theorems:TH-23），
    /// 但不能按窗口复述；60s 与 <see cref="PresentTickHeartbeatMs"/> 同量级。
    /// </summary>
    public const int DegradationHeartbeatMs = 60_000;

    /// <summary>
    /// 降级账的首发条数：每个（主体,形状）只需首次可见。
    /// <para>旧值 3 让每个新主体耗尽 3 条同形行（本份日志 <c>face_degraded</c> 10 行里 4 行是首发段重复），
    /// 而「同一主体同一形状再来一次」不是新证据；首次必发仍不抽样。</para>
    /// </summary>
    public const int DegradationBurst = 1;

    /// <summary>瞬态缺面（本拍不出新帧，上一帧留屏）的结论键。</summary>
    public const string TransientFaceKey = "surface.card-face.transient";

    /// <summary>指针成员合并窗口：同一窗口内多次移动只发布一次（原 <c>_lastPointerDirtyMs</c> 的 16ms）。</summary>
    public const int PointerCoalesceMs = 16;

    /// <summary>空拍并入窗口（与原 <c>_lastEmptyFrameLogMs</c> 的 1s 一致）。</summary>
    public const int FrameTimingMs = 1000;

    /// <summary>
    /// 帧拍证据「变化」也遵守的最小间隔：脏源类别逐帧来回切换时，变化分支不得逐帧放行
    /// （窗口只在未变时生效 ⇒ 变化即发等于每帧一行）。
    /// </summary>
    public const int FrameTimingMinIntervalMs = 1000;

    /// <summary>采集封送等待证据窗口。</summary>
    public const int CaptureWaitMs = 1000;

    /// <summary>合成线程归属证据窗口。</summary>
    public const int ComposeThreadMs = 1000;

    /// <summary>批量通道回退可见化窗口（原 <c>_lastBatchFallbackLogMs</c> 的 5s）。</summary>
    public const int BatchFallbackMs = 5000;

    /// <summary>背景纹理发布汇总窗口。</summary>
    public const int TexturePublishMs = 1000;

    /// <summary>单卡路径帧段预建失败窗口（与批量回退同一量级，避免逐卡刷）。</summary>
    public const int FrameSectionFallbackMs = 5000;

    /// <summary>「帧已合成」的兜底窗口（与原 <c>_lastComposedLogMs</c> 的 1s 一致）。</summary>
    public const int FrameComposedMs = 1000;

    /// <summary>
    /// 合成分段计时行的兜底窗口。必须显著大于实测帧周期，否则「每窗口 1 行」退化为「每帧 1 行」
    /// （帧周期 ≈ 该窗口时，采样分支对每一帧都成立，闸等于直通）。
    /// </summary>
    public const int FrameSegmentsMs = 5000;

    /// <summary>缓存账心跳窗口（与原 <c>CacheBeatIntervalMs</c> 的 5s 一致）。</summary>
    public const int CacheBeatMs = 5000;

    /// <summary>启动期必打的前若干代（原各点手写的 <c>generation &lt;= 3</c>；启动证据不抽样）。</summary>
    public const int FrameBurstGenerations = 3;

    /// <summary>慢帧判据（合成分段耗时 ≥ 1s 必打；慢帧不抽样）。</summary>
    public const int SlowFrameMs = 1000;

    /// <summary>
    /// 刷新失败行同（槽|阶段|主体|重试类）的重复窗口：窗口内只落首发；窗口到期落
    /// <c>surface.refresh.failed.repeat</c> 并带折叠计数（<see cref="SurfaceFrameRefreshRenderer"/> 消费）。
    /// </summary>
    public const int RefreshFailedRepeatMs = 30_000;

    /// <summary>「拍」的时长：必发类别的计数窗口（与心跳 1s 同口径）。</summary>
    public const int BeatMs = 1000;

    /// <summary>
    /// **拍级总量上限**：同一拍（<see cref="BeatMs"/> 窗口，按主体分账）内经 <c>Emit*</c> 入口落盘的
    /// **主行总数**不超过本值。
    /// <para>为什么必须有它：每键的窗口只表达「该键最多 1 行」，Σ(键) 没有上界——6 个键同时活跃时
    /// 同一拍就是 6 行（本份日志稳态 4–7 行/拍）。键级预算与拍级预算是两个判据，前者管「噪声」，
    /// 后者管「总量」；缺后者时新增任何一个键都会线性抬高全量。</para>
    /// <para>超限不丢发生量：被折叠的行计入下一次放行时回填的 <c>surface.log.suppressed</c>
    /// （source=<see cref="BeatBudgetKey"/>），折叠行本身也受同一上限约束（≤1 行/拍）。</para>
    /// </summary>
    private const int BeatRowsPerSecond = 6;

    /// <summary>拍级总量上限的受控键：既是闸键，也是折叠行的 <c>source</c>（同源，禁两套字面量）。</summary>
    private const string BeatBudgetKey = "surface.beat.budget";

    /// <summary>相位账的兜底窗口（只有来源/中止变化才必发，其余每秒最多一条）。</summary>
    public const int PhaseAccountMs = 1000;

    /// <summary>
    /// **形状签名类别**的兜底心跳（毫秒）：形状（结构事实）未变时不逐拍复述，只按本心跳留一条「仍在」的证据。
    /// <para>为什么是 10–60 s：这类事实（心跳计数元组 / 相位集合 / 线程归属 / 预算形状）变化很慢，
    /// 1 s 兜底等于每拍一行（本份启动日志 125 行 <c>present_tick</c> 即此）；而完全无兜底会让
    /// 「未合成 / 没跑相位」失去唯一出口（违反 theorems:TH-23）。</para>
    /// </summary>
    public const int PresentTickHeartbeatMs = 60_000;

    /// <summary>
    /// 呈现心跳形状**变化**时的最小间隔：链路码在帧交付切换时 3s 内可跳 3–4 次，
    /// 每次都是「形状变化」⇒ 只靠心跳拦不住。1.5s 让同一窗口至多 2 行；被压的变化由
    /// <c>surface.log.suppressed</c>（source=present_tick）回填，发生量不丢。
    /// </summary>
    public const int PresentTickMinIntervalMs = 1500;

    /// <summary>
    /// 呈现心跳首发酵：只保首发 1 条。
    /// <para>旧值 3 会让启动段 2 s 内落 3 行（首发段 force=true 绕过最小间隔），与「3 s ≤2 行」判据冲突；
    /// 首个呈现拍已证明「呈现循环在跑」，后续变化由 <see cref="PresentTickMinIntervalMs"/> 节流。</para>
    /// </summary>
    public const int PresentTickBurst = 1;

    /// <summary>「帧已合成」形状未变时的心跳（首 3 帧必发之外）。</summary>
    public const int FrameComposedHeartbeatMs = 10_000;

    /// <summary>相位账形状未变时的心跳。</summary>
    public const int PhaseAccountHeartbeatMs = 30_000;

    /// <summary>段池预算形状未变时的心跳。</summary>
    public const int PoolBudgetHeartbeatMs = 30_000;

    /// <summary>合成线程归属形状未变时的心跳。</summary>
    public const int ComposeThreadHeartbeatMs = 60_000;

    /// <summary>
    /// **必发类别**的完整枚举（唯一声明处）：这些键不受「窗口合并」支配，但也不是无限放行——
    /// 每个键声明**每拍行数上限**，超出部分折叠并回填 <c>surface.log.suppressed</c>（不丢发生量）。
    /// <para>为什么必须有它：此前「必须每次必发」靠调用点传 <c>force: true</c> 实现，
    /// 于是 <c>engine.pool.budget</c> 在 36s 内落了 211 行（占整份日志 52.8%），而限频层对它完全没起作用。
    /// 布尔只能表达「绕过」，不能表达「绕过之后的上限」；类别 + 逐键预算才能同时表达两者。</para>
    /// <para>新增键进入本表 = 一次显式决策；调用 <see cref="EmitEveryBeat"/> 但键不在表内 ⇒ 直接抛
    /// （禁「先绕过再说」的默认放行）。</para>
    /// </summary>
    public static readonly IReadOnlyList<EveryBeatBudget> EveryBeatBudgets = Array.Empty<EveryBeatBudget>();
    // 当前无成员：段池预算账已迁入 ShapeBudgets（形状集合身份变化才发 + 心跳兜底）。
    // 空表 = 任何键都不能走 EmitEveryBeat（该入口对未声明的键直接抛），不是默认放行。

    /// <summary>
    /// **窗口合并类别**的完整枚举（唯一声明处）：没有任何「必发」语义，窗口内最多一行。
    /// <para>窗口值只在此声明，发射点不再自带毫秒常量（见类注释）。</para>
    /// </summary>
    public static readonly IReadOnlyList<WindowBudget> WindowBudgets = new[]
    {
        new WindowBudget(CaptureWaitKey, CaptureWaitMs),
        // 合成线程归属（ComposeThreadKey）已迁入 ShapeBudgets：线程身份是结构事实，
        // 不是「窗口内累计/增量」；用 1s 窗口表达只会让恒定线程号每秒复述一行。
    };

    /// <summary>
    /// **状态变化必发类别**的完整枚举（唯一声明处）：调用点给一个状态快照，快照变化 ⇒ 必发；
    /// 未变 ⇒ 按本表声明的兜底窗口放行（≤1 行/窗口）。
    /// <para>为什么单列一类：这类事实既不能「每拍必发」（同形会刷屏），也不能纯窗口（变化会被压到下一秒），
    /// 而布尔 <c>force</c> 只能表达「本条绕过」，表达不了「什么算变化 + 未变时的兜底」。</para>
    /// </summary>
    public static readonly IReadOnlyList<StateChangeBudget> StateChangeBudgets = new[]
    {
        // 每拍证据行：outcome/trigger/交付/合成身份（合成代次）变化才发，空拍同形按 1s 兜底。
        // 最小间隔 = 同一个 1s：脏源类别逐帧切换（pointer ↔ pointer-state ↔ paint-missing）时，
        // 「变化即发」等于每帧一行（实测 132 行 / 57s，占全量 33%）。
        new StateChangeBudget(FrameTimingKey, FrameTimingMs, 0, FrameTimingMinIntervalMs),
        // 相位账（PhaseAccountKey）与合成明细（FrameComposedKey）已迁入 ShapeBudgets：
        // 它们的「状态」是结构集合，不是每拍测量值；1s 兜底会让恒定事实每秒复述一行。
    };

    /// <summary>
    /// **首发或过阈必发类别**的完整枚举（唯一声明处）：这类事实既不是「窗口合并」（过阈样本不许抽样），
    /// 也不是「状态变化」（统计值每帧都在变，按变化发等于每帧发）。
    /// <para>调用点只给实测值，阈值/首发条数/兜底窗口全部在此声明。</para>
    /// </summary>
    public static readonly IReadOnlyList<ThresholdBudget> ThresholdBudgets = new[]
    {
        // 合成分段计时：慢帧（≥1s）逐个必打、首 3 帧必打，其余按 1s 采样。
        new ThresholdBudget(FrameSegmentsKey, FrameBurstGenerations, SlowFrameMs, FrameSegmentsMs),
    };

    /// <summary>
    /// **形状签名类别**的完整枚举（唯一声明处）：调用点提交**只含结构事实**的签名，签名变化 ⇒ 必发；
    /// 未变 ⇒ 按本表声明的心跳兜底（≤1 行/心跳）。
    /// <para>为什么必须单列一类：原「状态变化必发」表的兜底窗口是 1 s，而它的调用点又把测量值
    /// （降级条数、相位毫秒、预算代次）拼进了签名 ⇒ 签名每拍都"变化"，窗口分支永不生效，
    /// 闸退化为直通（本份启动日志 17/17 帧 `compose.segments` 全被判慢帧、`composed` 全被判变化）。
    /// 本类把「什么算形状」写进声明，调用点只交出结构，不再交出测量。</para>
    /// <para>新增键进入本表 = 一次显式决策；调用 <see cref="EmitOnShape"/> 但键不在表内 ⇒ 直接抛
    /// （禁「先绕过再说」的默认放行）。</para>
    /// </summary>
    public static readonly IReadOnlyList<ShapeBudget> ShapeBudgets = new[]
    {
        // 呈现心跳：计数元组/分支码是形状，挂载时长（sinceMountMs）不是；形状不变时每分钟留一条。
        // 帧交付状态切换时链路码会来回跳 ⇒ 变化也必须守住最小间隔（首发段不受限）。
        new ShapeBudget(PresentTickKey, PresentTickHeartbeatMs, PresentTickBurst, PresentTickMinIntervalMs),
        // 帧已合成与相位账已迁入 ConclusionBudgets：同一结论复述不构成新事实，心跳只会让它按秒复活。
        // 段池预算：预算三元组与形状集合身份变化才发；代次与淘汰量逐拍变，不进形状。
        new ShapeBudget(PoolBudgetKey, PoolBudgetHeartbeatMs),
        // 合成线程归属：线程身份变化才发；稳态恒为同一对线程号。
        new ShapeBudget(ComposeThreadKey, ComposeThreadHeartbeatMs),
        // G7 降级账七处收敛：去重键 = (code, subject) 由 shape 承载，折叠计数回填 surface.log.suppressed。
        // 全部按首发 1 条 + 60s 心跳（首次必发不抽样，同形重复不是新证据，稳态不逐拍复述）。
        new ShapeBudget(LightDegradedKey, DegradationHeartbeatMs, DegradationBurst),
        new ShapeBudget(AnchorUnboundKey, DegradationHeartbeatMs, DegradationBurst),
        new ShapeBudget(FaceDegradedKey, DegradationHeartbeatMs, DegradationBurst),
        new ShapeBudget(FaceBelowMinimumKey, DegradationHeartbeatMs, DegradationBurst),
        new ShapeBudget(CarrierOutOfBoundsKey, DegradationHeartbeatMs, DegradationBurst),
        new ShapeBudget(PropertyFaceKey, DegradationHeartbeatMs, DegradationBurst),
        new ShapeBudget(PropertyStrokeKey, DegradationHeartbeatMs, DegradationBurst),
    };

    /// <summary>
    /// **结论闸**的完整枚举（唯一声明处）：调用点提交**结论键**（只含结论内容），
    /// 与上次已落盘的不同才发；相同 ⇒ 只累计折叠数，**无心跳**（同一结论复述不是新事实）。
    /// <para>与 <see cref="ShapeBudgets"/> 的判据差异只在「未变时是否放行」：心跳是「仍在」证据，
    /// 对结论行则会把恒定结论按心跳周期复活（本份日志里 <c>composed</c>/<c>phases</c> 的逐拍同形行即此）。</para>
    /// <para>新增键进入本表 = 一次显式决策；调用 <see cref="EmitOnConclusion"/> 但键不在表内 ⇒ 直接抛。</para>
    /// </summary>
    public static readonly IReadOnlyList<ShapeBudget> ConclusionBudgets = new[]
    {
        // 帧已合成：档/玻璃/原因/后端/环境/是否有降级 组成结论；同一结论不因心跳复活。
        new ShapeBudget(FrameComposedKey, 0),
        // 相位账：来源/中止/九相位状态组成结论；相位毫秒与帧号不进结论。
        new ShapeBudget(PhaseAccountKey, 0),
        // 瞬态缺面：槽/卡/材质槽/原因组成结论；同一结论不因每拍重试复活。
        new ShapeBudget(TransientFaceKey, 0),
        // 每拍健康行：结论 = 结果|触发类别|失败码|交付|合成是否跑；耗时与命中/脏计数不进结论。
        new ShapeBudget(HealthKey, 0),
    };

    /// <summary>「快照面缺失」报告的受控键（<c>SkinDecorator_skipped</c> 的发射闸）。</summary>
    public const string SkippedReportKey = "SkinDecorator.skipped";

    /// <summary>「快照面缺失」首段逐条落盘的条数（之后转入窗口限频）。</summary>
    public const int SkippedReportBurst = 3;

    /// <summary>「快照面缺失」首段之后的窗口（与原手写「每 5s 一条」一致）。</summary>
    public const int SkippedReportMs = 5000;

    /// <summary>受控键：<c>{事实}|{主体}</c>；主体为空 ⇒ 全局桶（禁把时间戳/尺寸等易变值放进主体）。</summary>
    public static string Key(string messageId, string? subject)
        => string.IsNullOrEmpty(subject) ? messageId : messageId + "|" + subject;

    /// <summary>窗口内是否允许发射（固定窗口，转发单一实现）。</summary>
    public static bool ShouldEmit(string messageId, int windowMs, string? subject = null)
        => Common.Diagnostics.LogEmissionGate.ShouldEmit(Key(messageId, subject), windowMs);

    /// <summary>
    /// 变化必发 + 窗口兜底：<paramref name="fingerprint"/> 与上次放行不同 ⇒ 必发；
    /// 相同 ⇒ 按 <paramref name="windowMs"/> 兜底（≤0 ⇒ 纯「变化才发」）。
    /// </summary>
    public static bool ShouldEmitChanged(
        string messageId, string? subject, string? fingerprint, int windowMs, bool force = false)
        => Common.Diagnostics.LogEmissionGate.ShouldEmitChanged(Key(messageId, subject), fingerprint, windowMs, force);

    /// <summary>取走并清零该键窗口内被折叠的条数（用于「首见一条 + 折叠 N 条」）。</summary>
    public static long ConsumeSuppressed(string messageId, string? subject = null)
        => Common.Diagnostics.LogEmissionGate.ConsumeSuppressed(Key(messageId, subject));

    /// <summary>取走指针成员合并的折叠数（事件合并的计数，随下一帧 timing 回填；调用点不再直接持有键）。</summary>
    /// <param name="subject">窗口键（空 ⇒ 全局桶）。</param>
    public static long ConsumePointerSuppressed(string? subject = null)
        => ConsumeSuppressed(PointerCoalesceKey, subject);

    /// <summary>
    /// 折叠账的汇总窗口：同一 (窗口, source) 在一个窗口内只落一行，<c>suppressed</c> 是该窗口的累计条数。
    /// <para>为什么折叠账必须汇总：折叠行是「抑制器的自述」。此前每个抑制事件各落一行，
    /// 于是 `windowMs=16` 的指针合并变成每帧一行；抑制器的输出比被抑制者更密时，
    /// 压日志的手段本身就是最大的噪声源。汇总后每源每窗口至多一行，且条数不丢。</para>
    /// </summary>
    public const int FoldReportMs = 30_000;

    private static readonly object FoldGate = new();
    private static readonly Dictionary<string, FoldBucket> FoldLedger = new(StringComparer.Ordinal);

    /// <summary>单 (窗口, source) 的折叠账：上次落盘时刻 + 待回填累计量。</summary>
    private sealed class FoldBucket
    {
        public long LastMs;
        public long Pending;
    }

    /// <summary>
    /// 折叠账的唯一落盘点：按 (窗口, source) 汇总，窗口内至多一行。
    /// <para>调用点只交「本次压了几条」，不再各自拼 <c>surface.log.suppressed</c> 载荷：
    /// 六个发射点各写一份同形对象 = 同一事实的六个写者。汇总状态集中在此，
    /// 各发射点只补窗口身份（<paramref name="window"/>）。</para>
    /// </summary>
    /// <param name="window">窗口身份（窗体 id 或 <c>global</c>）。</param>
    /// <param name="source">被折叠的键（= 该主行的 msgId）。</param>
    /// <param name="suppressed">本次被折叠的条数；≤0 ⇒ 无事实，不记账。</param>
    public static void ReportFolded(string window, string source, long suppressed)
    {
        if (suppressed <= 0) return;

        var now = Environment.TickCount64;
        var key = window + "|" + source;
        long emit;
        lock (FoldGate)
        {
            if (!FoldLedger.TryGetValue(key, out var bucket))
            {
                bucket = new FoldBucket();
                FoldLedger[key] = bucket;
            }

            bucket.Pending += suppressed;
            if (now - bucket.LastMs < FoldReportMs) return;

            bucket.LastMs = now;
            emit = bucket.Pending;
            bucket.Pending = 0;
        }

        SurfaceCompatLog.Log("surface.log.suppressed", new
        {
            window,
            source,
            windowMs = FoldReportMs,
            suppressed = emit,
        });
    }

    private static readonly object BeatGate = new();
    private static readonly Dictionary<string, long> BeatFolded = new(StringComparer.Ordinal);

    /// <summary>
    /// 拍级总量判定（**编排**；判定执行体仍是 <see cref="Common.Diagnostics.LogEmissionGate"/>，不新增限频实现）。
    /// <para>放行 ⇒ <paramref name="foldedRows"/> 为上一拍被本级折叠、尚未回填的行数（由调用方随主行落一条折叠行，
    /// 对齐 theorems:TH-23：否定结果必须有独立载体）；不放行 ⇒ 本次落盘被折叠并计入下一拍回填。</para>
    /// </summary>
    /// <param name="subject">主体（空 ⇒ 全局桶；与键级窗口同主体，避免跨窗口串账）。</param>
    /// <param name="foldedRows">待回填的折叠行数（放行时有效）。</param>
    /// <returns>true ⇒ 本拍尚未用尽总量额度。</returns>
    private static bool TryEnterBeat(string? subject, out long foldedRows)
    {
        var key = Key(BeatBudgetKey, subject);
        if (!Common.Diagnostics.LogEmissionGate.ShouldEmit(key, BeatMs, BeatRowsPerSecond))
        {
            lock (BeatGate)
            {
                if (BeatFolded.Count >= 256) BeatFolded.Clear();
                BeatFolded[key] = (BeatFolded.TryGetValue(key, out var pending) ? pending : 0) + 1;
            }

            foldedRows = 0;
            return false;
        }

        lock (BeatGate)
        {
            foldedRows = BeatFolded.TryGetValue(key, out var folded) ? folded : 0;
            if (foldedRows > 0) BeatFolded[key] = 0;
        }

        return true;
    }

    /// <summary>
    /// 「窗口判定 → 取走折叠数」两步的唯一实现（判定与取走必须成对，且顺序固定）。
    /// <para><see cref="EmitCoalesced"/>、<see cref="EmitEveryBeat"/> 与 <see cref="ShouldEmitBurstThenWindow"/>
    /// 都经这里，避免同一对步骤在多个入口各写一遍后再慢慢漂移。</para>
    /// </summary>
    /// <param name="messageId">闸的受控键前缀。</param>
    /// <param name="windowMs">窗口毫秒。</param>
    /// <param name="subject">主体（空 ⇒ 全局桶）。</param>
    /// <param name="suppressed">本条放行时被抑制的累计条数；未放行 ⇒ 0。</param>
    /// <returns>true ⇒ 本条放行。</returns>
    private static bool TryConsume(string messageId, int windowMs, string? subject, out long suppressed)
    {
        suppressed = 0;
        if (!ShouldEmit(messageId, windowMs, subject)) return false;

        suppressed = ConsumeSuppressed(messageId, subject);
        return true;
    }

    /// <summary>
    /// 窗口合并类别的**唯一入口**：本条只表达「按窗口合并」，不表达任何绕过。
    /// <para>为什么需要独立入口：这类事实（纹理发布 / 段回退汇总）的载荷本身就是「窗口内的增量或累计」
    /// （<c>Interlocked.Exchange(...,0)</c> 取差值、计数器相减），语义上就属于窗口；此前经
    /// <c>Emit(..., force: false, ...)</c> 调用，布尔位置既可能是「必发」也可能是「合并」，读者无法从调用点判断。
    /// 现在窗口必须为正：无窗口 = 不限频，那是必发类别（<see cref="EmitEveryBeat"/> + 每拍上限）的事，不在此处开口子。</para>
    /// </summary>
    /// <param name="messageId">受控键前缀。</param>
    /// <param name="windowMs">正窗口毫秒；≤0 ⇒ 抛（禁以「合并且不限频」冒充必发）。</param>
    /// <param name="subject">主体（空 ⇒ 全局桶）。</param>
    /// <param name="emitFold">折叠行落盘（source, windowMs, suppressed）。</param>
    /// <param name="emitMain">主行落盘（suppressed）。</param>
    /// <returns>true ⇒ 本次主行已落盘；false ⇒ 被窗口抑制（计入互折数）。</returns>
    public static bool EmitCoalesced(
        string messageId,
        int windowMs,
        string? subject,
        Action<string, int, long> emitFold,
        Action<long> emitMain)
    {
        if (windowMs <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(windowMs), windowMs,
                $"'{messageId}' 走窗口合并类别却没有正窗口：不限频的键必须归入必发类别并在 EveryBeatBudgets 声明每拍上限。");
        }

        long suppressed;
        if (!TryConsume(messageId, windowMs, subject, out suppressed)) return false;

        if (suppressed > 0) emitFold(messageId, windowMs, suppressed);
        // 拍级总量上限：本条已确认「键级」应发，此处只判「本拍还有没有额度」。
        if (!TryEnterBeat(subject, out var beatFolded)) return false;
        if (beatFolded > 0) emitFold(BeatBudgetKey, BeatMs, beatFolded);
        emitMain(suppressed);
        return true;
    }

    /// <summary>
    /// 必发类别的**唯一入口**：键必须在 <see cref="EveryBeatBudgets"/> 里声明过，逐键每拍最多 N 行。
    /// <para>与原先「传 <c>force:true</c> 绕过」的区别：布尔只能表达「绕过」，本入口表达「绕过 + 上限」。
    /// 超限部分不丢：窗口内的抑制条数会随下一条主行回填到折叠行。</para>
    /// </summary>
    /// <param name="messageId">受控键（须已在 <see cref="EveryBeatBudgets"/> 声明）。</param>
    /// <param name="subject">主体（空 ⇒ 全局桶）。</param>
    /// <param name="emitFold">折叠行落盘（source, windowMs, suppressed）。</param>
    /// <param name="emitMain">主行落盘（suppressed）。</param>
    /// <returns>true ⇒ 本次主行已落盘；false ⇒ 本拍额度已用尽（计入互折数）。</returns>
    public static bool EmitEveryBeat(
        string messageId,
        string? subject,
        Action<string, int, long> emitFold,
        Action<long> emitMain)
    {
        var cap = EveryBeatCapOf(messageId);
        if (!Common.Diagnostics.LogEmissionGate.ShouldEmit(Key(messageId, subject), BeatMs, cap))
        {
            return false;
        }

        var suppressed = ConsumeSuppressed(messageId, subject);
        if (suppressed > 0) emitFold(messageId, BeatMs, suppressed);
        emitMain(suppressed);
        return true;
    }

    /// <summary>
    /// 取必发类别的每拍上限；未在 <see cref="EveryBeatBudgets"/> 声明 ⇒ 抛（禁默认放行）。
    /// </summary>
    private static int EveryBeatCapOf(string messageId)
    {
        foreach (var budget in EveryBeatBudgets)
        {
            if (string.Equals(budget.MessageId, messageId, StringComparison.Ordinal)) return budget.MaxRowsPerBeat;
        }

        throw new InvalidOperationException(
            $"'{messageId}' 未在 SurfaceLogEmission.EveryBeatBudgets 声明每拍行数上限："
            + "必发类别必须逐键声明（禁以 force:true 绕过限频）。");
    }

    /// <summary>
    /// **窗口合并类别**的唯一入口：窗口取自 <see cref="WindowBudgets"/>（调用点不再自带毫秒常量）。
    /// <para>语义：窗口内最多一行；被折叠的条数取走并回填 <c>surface.log.suppressed</c>（不丢发生量）。</para>
    /// </summary>
    /// <param name="messageId">受控键（须已在 <see cref="WindowBudgets"/> 声明）。</param>
    /// <param name="subject">主体（空 ⇒ 全局桶）。</param>
    /// <param name="emitFold">折叠行落盘（source, windowMs, suppressed），仅在 suppressed &gt; 0 时调用。</param>
    /// <param name="emitMain">主行落盘（suppressed），本条放行时调用一次。</param>
    /// <returns>true ⇒ 本条主行已落盘。</returns>
    public static bool EmitWindowed(
        string messageId,
        string? subject,
        Action<string, int, long> emitFold,
        Action<long> emitMain)
    {
        var windowMs = WindowOf(messageId);
        long suppressed;
        if (!TryConsume(messageId, windowMs, subject, out suppressed)) return false;

        if (suppressed > 0) emitFold(messageId, windowMs, suppressed);
        if (!TryEnterBeat(subject, out var beatFolded)) return false;
        if (beatFolded > 0) emitFold(BeatBudgetKey, BeatMs, beatFolded);
        emitMain(suppressed);
        return true;
    }

    /// <summary>
    /// **状态变化必发类别**的唯一入口：<paramref name="state"/> 与该键上次放行时不同 ⇒ 必发；
    /// 相同 ⇒ 按 <see cref="StateChangeBudgets"/> 的兜底窗口放行。
    /// <para>判据边界：调用点只声明「哪些字段构成状态快照」，比较与节流全部在闸内
    /// （禁在调用点先算 <c>changed</c> 再传布尔）。</para>
    /// <para>上限：每键每拍一次调用 × 一个快照 ⇒ ≤1 行/拍；跨拍由兜底窗口约束。</para>
    /// </summary>
    /// <param name="messageId">受控键（须已在 <see cref="StateChangeBudgets"/> 声明）。</param>
    /// <param name="subject">主体（空 ⇒ 全局桶）。</param>
    /// <param name="state">状态快照（空串是合法状态，不得用 null 表示「未知」）。</param>
    /// <param name="emitFold">折叠行落盘（source, windowMs, suppressed），仅在 suppressed &gt; 0 时调用。</param>
    /// <param name="emitMain">主行落盘（suppressed），本条放行时调用一次。</param>
    /// <returns>true ⇒ 本条主行已落盘。</returns>
    public static bool EmitOnChange(
        string messageId,
        string? subject,
        string state,
        Action<string, int, long> emitFold,
        Action<long> emitMain)
    {
        if (!ShouldEmitOnChange(messageId, subject, state)) return false;

        var windowMs = StateChangeBudgetOf(messageId).WindowMs;
        var suppressed = ConsumeSuppressed(messageId, subject);
        if (suppressed > 0) emitFold(messageId, windowMs, suppressed);
        if (!TryEnterBeat(subject, out var beatFolded)) return false;
        if (beatFolded > 0) emitFold(BeatBudgetKey, BeatMs, beatFolded);
        emitMain(suppressed);
        return true;
    }

    /// <summary>
    /// 「状态变化必发」类别的判定式入口（只回答发不发，落盘由调用方决定）：
    /// 状态快照变化 ⇒ 必发；首 <see cref="StateChangeBudget.FirstN"/> 次 ⇒ 必发；其余按声明的兜底窗口。
    /// <para>判定与节流全部在闸内：调用点只声明「哪些字段构成状态快照」，
    /// 不得先算 <c>changed</c> 再传布尔（那会重新引入布尔面）。</para>
    /// </summary>
    /// <param name="messageId">受控键（须已在 <see cref="StateChangeBudgets"/> 声明）。</param>
    /// <param name="subject">主体（空 ⇒ 全局桶）。</param>
    /// <param name="state">状态快照（空串是合法状态，不得用 null 表示「未知」）。</param>
    /// <returns>true ⇒ 本条应落盘。</returns>
    public static bool ShouldEmitOnChange(string messageId, string? subject, string state)
    {
        var budget = StateChangeBudgetOf(messageId);
        var burst = budget.FirstN > 0
                    && Common.Diagnostics.LogEmissionGate.ShouldEmit(
                        Key(messageId + ".burst", subject), int.MaxValue, budget.FirstN);

        return Common.Diagnostics.LogEmissionGate.ShouldEmitChanged(
            Key(messageId, subject), state, budget.WindowMs, burst, budget.MinIntervalMs);
    }

    /// <summary>
    /// **形状签名类别**的判定式入口：<paramref name="shape"/> 与该键上次放行的形状不同 ⇒ 必发；
    /// 相同 ⇒ 按 <see cref="ShapeBudgets"/> 的心跳放行。
    /// <para>调用点只提交结构事实（集合成员 / 身份 / 分支码）；毫秒、代次、条数、帧号一律不进签名
    /// （进了就是把测量值当状态，窗口/心跳分支将永不生效）。</para>
    /// </summary>
    /// <param name="messageId">受控键（须已在 <see cref="ShapeBudgets"/> 声明）。</param>
    /// <param name="subject">主体（空 ⇒ 全局桶）。</param>
    /// <param name="shape">形状签名（空串是合法形状，不得用 null 表示「未知」）。</param>
    /// <returns>true ⇒ 本条应落盘。</returns>
    public static bool ShouldEmitOnShape(string messageId, string? subject, string shape)
    {
        var budget = ShapeBudgetOf(messageId);
        var burst = budget.FirstN > 0
                    && Common.Diagnostics.LogEmissionGate.ShouldEmit(
                        Key(messageId + ".burst", subject), int.MaxValue, budget.FirstN);

        return Common.Diagnostics.LogEmissionGate.ShouldEmitChanged(
            Key(messageId, subject), shape, budget.HeartbeatMs, burst, budget.MinIntervalMs);
    }

    /// <summary>
    /// **形状签名类别**的唯一入口：判定 → 取走折叠数 → 折叠行 → 主行。
    /// <para>抑制条数不丢：窗口/心跳内未放行的次数由闸计数，本条放行时经 <paramref name="emitFold"/>
    /// 回填 <c>surface.log.suppressed</c>（theorems:TH-23：否定结果必须有独立载体）。</para>
    /// </summary>
    /// <param name="messageId">受控键（须已在 <see cref="ShapeBudgets"/> 声明）。</param>
    /// <param name="subject">主体（空 ⇒ 全局桶）。</param>
    /// <param name="shape">形状签名（只含结构事实）。</param>
    /// <param name="emitFold">折叠行落盘（source, heartbeatMs, suppressed），仅在 suppressed &gt; 0 时调用。</param>
    /// <param name="emitMain">主行落盘（suppressed），本条放行时调用一次。</param>
    /// <returns>true ⇒ 本条主行已落盘。</returns>
    public static bool EmitOnShape(
        string messageId,
        string? subject,
        string shape,
        Action<string, int, long> emitFold,
        Action<long> emitMain)
    {
        if (!ShouldEmitOnShape(messageId, subject, shape)) return false;

        var windowMs = ShapeBudgetOf(messageId).HeartbeatMs;
        var suppressed = ConsumeSuppressed(messageId, subject);
        if (suppressed > 0) emitFold(messageId, windowMs, suppressed);
        if (!TryEnterBeat(subject, out var beatFolded)) return false;
        if (beatFolded > 0) emitFold(BeatBudgetKey, BeatMs, beatFolded);
        emitMain(suppressed);
        return true;
    }

    /// <summary>
    /// 降级账形状签名的**收敛入口**（G7 五处共用）：调用点只交 msgId + 主体 + 形状 + 主行落盘，
    /// 折叠行统一走 <see cref="ReportFolded"/>（source = 主行 msgId，窗口 = global）。
    /// <para>为什么必须共用：五处各写一套「每键一次/每实例一次/事后折叠」就是五套去重实现；
    /// 本入口把「判定 → 取折叠数 → 落折叠行 → 落主行」的顺序固定在单点。</para>
    /// </summary>
    /// <param name="messageId">受控键（须已在 <see cref="ShapeBudgets"/> 声明）。</param>
    /// <param name="subject">主体（去重键的 subject 分量）。</param>
    /// <param name="shape">形状签名（去重键的 code 分量；只含结构事实）。</param>
    /// <param name="emitMain">主行落盘（放行时调用一次）。</param>
    /// <returns>true ⇒ 本条主行已落盘。</returns>
    public static bool EmitOnShape(
        string messageId,
        string? subject,
        string shape,
        Action emitMain)
    {
        return EmitOnShape(
            messageId,
            subject,
            shape,
            (source, _, suppressed) => ReportFolded("global", source, suppressed),
            _ => emitMain());
    }

    /// <summary>
    /// **结论闸**的判定式入口：结论键与上次已落盘的相同 ⇒ false（只累计折叠数），不同 ⇒ true。
    /// <para>无心跳：结论相同即同一事实，复述不产生新判据。每拍仍受 <see cref="TryEnterBeat"/> 总账约束。</para>
    /// </summary>
    /// <param name="messageId">受控键（须已在 <see cref="ConclusionBudgets"/> 声明）。</param>
    /// <param name="subject">主体（空 ⇒ 全局桶）。</param>
    /// <param name="conclusion">结论键（只含结论内容）。</param>
    /// <returns>true ⇒ 本条应落盘。</returns>
    public static bool ShouldEmitOnConclusion(string messageId, string? subject, string conclusion)
    {
        var budget = ConclusionBudgetOf(messageId);
        if (budget.HeartbeatMs > 0)
        {
            throw new InvalidOperationException(
                $"'{messageId}' 在 SurfaceLogEmission.ConclusionBudgets 声明了心跳 {budget.HeartbeatMs}ms："
                + "结论闸不允许心跳（同一结论的周期复述不是新事实）。");
        }

        return Common.Diagnostics.LogEmissionGate.ShouldEmitChanged(
            Key(messageId, subject), conclusion, int.MaxValue, force: false);
    }

    /// <summary>
    /// **结论闸**的唯一入口：判定 → 取走折叠数 → 折叠行 → 主行。
    /// <para>抑制条数不丢：同一结论被压下的次数在放行时经 <paramref name="emitFold"/> 回填（theorems:TH-23）。</para>
    /// </summary>
    /// <param name="messageId">受控键（须已在 <see cref="ConclusionBudgets"/> 声明）。</param>
    /// <param name="subject">主体（空 ⇒ 全局桶）。</param>
    /// <param name="conclusion">结论键（只含结论内容）。</param>
    /// <param name="emitFold">折叠行落盘（source, windowMs, suppressed），仅在 suppressed &gt; 0 时调用。</param>
    /// <param name="emitMain">主行落盘（suppressed），本条放行时调用一次。</param>
    /// <returns>true ⇒ 本条主行已落盘。</returns>
    public static bool EmitOnConclusion(
        string messageId,
        string? subject,
        string conclusion,
        Action<string, int, long> emitFold,
        Action<long> emitMain)
    {
        if (!ShouldEmitOnConclusion(messageId, subject, conclusion)) return false;

        var suppressed = ConsumeSuppressed(messageId, subject);
        if (suppressed > 0) emitFold(messageId, 0, suppressed);
        if (!TryEnterBeat(subject, out var beatFolded)) return false;
        if (beatFolded > 0) emitFold(BeatBudgetKey, BeatMs, beatFolded);
        emitMain(suppressed);
        return true;
    }

    /// <summary>取结论闸的声明；未声明 ⇒ 抛（禁默认放行）。</summary>
    private static ShapeBudget ConclusionBudgetOf(string messageId)
    {
        foreach (var budget in ConclusionBudgets)
        {
            if (string.Equals(budget.MessageId, messageId, StringComparison.Ordinal)) return budget;
        }

        throw new InvalidOperationException(
            $"'{messageId}' 未在 SurfaceLogEmission.ConclusionBudgets 声明：结论闸必须逐键声明（禁默认放行）。");
    }

    /// <summary>
    /// 「首发或过阈必发」类别的判定式入口：<paramref name="value"/> ≥ 声明阈值 ⇒ 必发；
    /// 首 <see cref="ThresholdBudget.FirstN"/> 次 ⇒ 必发；其余按声明的兜底窗口。
    /// <para>阈值比较在此完成：调用点只给实测值，不再自算布尔。</para>
    /// </summary>
    /// <param name="messageId">受控键（须已在 <see cref="ThresholdBudgets"/> 声明）。</param>
    /// <param name="subject">主体（空 ⇒ 全局桶）。</param>
    /// <param name="value">本次实测值（与声明阈值同量纲）。</param>
    /// <returns>true ⇒ 本条应落盘。</returns>
    public static bool ShouldEmitBurstOrThreshold(string messageId, string? subject, double value)
    {
        var budget = ThresholdBudgetOf(messageId);
        var key = Key(messageId, subject);

        if (value >= budget.Threshold)
        {
            // 过阈=证据必发，并像 force 一样把兜底窗口锚点重置到本次（避免下一秒再补一条同形）。
            return Common.Diagnostics.LogEmissionGate.ShouldEmit(key, budget.WindowMs, 1, force: true);
        }

        var burst = budget.FirstN > 0
                    && Common.Diagnostics.LogEmissionGate.ShouldEmit(
                        Key(messageId + ".burst", subject), int.MaxValue, budget.FirstN);
        if (burst)
        {
            return Common.Diagnostics.LogEmissionGate.ShouldEmit(key, budget.WindowMs, 1, force: true);
        }

        return Common.Diagnostics.LogEmissionGate.ShouldEmit(key, budget.WindowMs);
    }

    /// <summary>取窗口合并类别的窗口；未声明 ⇒ 抛（禁默认放行）。</summary>
    private static int WindowOf(string messageId)
    {
        foreach (var budget in WindowBudgets)
        {
            if (string.Equals(budget.MessageId, messageId, StringComparison.Ordinal)) return budget.WindowMs;
        }

        throw new InvalidOperationException(
            $"'{messageId}' 未在 SurfaceLogEmission.WindowBudgets 声明窗口：窗口值必须单源声明。");
    }

    /// <summary>取状态变化类别的声明；未声明 ⇒ 抛（禁默认放行）。</summary>
    private static StateChangeBudget StateChangeBudgetOf(string messageId)
    {
        foreach (var budget in StateChangeBudgets)
        {
            if (string.Equals(budget.MessageId, messageId, StringComparison.Ordinal)) return budget;
        }

        throw new InvalidOperationException(
            $"'{messageId}' 未在 SurfaceLogEmission.StateChangeBudgets 声明兜底窗口：变化类别必须逐键声明。");
    }

    /// <summary>取形状签名类别的声明；未声明 ⇒ 抛（禁默认放行）。</summary>
    private static ShapeBudget ShapeBudgetOf(string messageId)
    {
        foreach (var budget in ShapeBudgets)
        {
            if (string.Equals(budget.MessageId, messageId, StringComparison.Ordinal)) return budget;
        }

        throw new InvalidOperationException(
            $"'{messageId}' 未在 SurfaceLogEmission.ShapeBudgets 声明心跳：形状类别必须逐键声明。");
    }

    /// <summary>取首发/过阈类别的声明；未声明 ⇒ 抛（禁默认放行）。</summary>
    private static ThresholdBudget ThresholdBudgetOf(string messageId)
    {
        foreach (var budget in ThresholdBudgets)
        {
            if (string.Equals(budget.MessageId, messageId, StringComparison.Ordinal)) return budget;
        }

        throw new InvalidOperationException(
            $"'{messageId}' 未在 SurfaceLogEmission.ThresholdBudgets 声明阈值/首发条数：该类必须逐键声明。");
    }

    /// <summary>
    /// 「首 N 条逐条 + 之后每窗口一条」的发射判定：把原手写的 <c>_skippedEmitted &gt;= 3 &amp;&amp; now - last &lt; 5000</c>
    /// 表达为**两个受控键**的组合，机制仍是 <see cref="Common.Diagnostics.LogEmissionGate"/>（无第二套限频实现）。
    /// <para>首段键窗口取 <c>int.MaxValue</c>：永不重置 ⇒ 最多放行 N 条；之后由窗口键接管。</para>
    /// </summary>
    /// <param name="messageId">主行 msgId。</param>
    /// <param name="burstCount">首段逐条条数（&lt;1 视为纯窗口限频）。</param>
    /// <param name="windowMs">首段之后的窗口毫秒。</param>
    /// <param name="subject">主体（空 ⇒ 全局桶）。</param>
    /// <param name="suppressed">本条落盘时被抑制的累计条数（不含本条）；未放行 ⇒ 0。</param>
    /// <returns>true ⇒ 本条应落盘。</returns>
    public static bool ShouldEmitBurstThenWindow(
        string messageId, int burstCount, int windowMs, string? subject, out long suppressed)
    {
        suppressed = 0;
        if (burstCount <= 0)
        {
            return TryConsume(messageId, windowMs, subject, out suppressed);
        }

        var burstKey = Key(messageId + ".burst", subject);
        if (Common.Diagnostics.LogEmissionGate.ShouldEmit(burstKey, int.MaxValue, burstCount))
        {
            suppressed = Common.Diagnostics.LogEmissionGate.ConsumeSuppressed(Key(messageId, subject));
            return true;
        }

        if (!ShouldEmit(messageId, windowMs, subject)) return false;
        suppressed = Common.Diagnostics.LogEmissionGate.ConsumeSuppressed(burstKey)
                     + Common.Diagnostics.LogEmissionGate.ConsumeSuppressed(Key(messageId, subject));
        return true;
    }

    /// <summary>「快照面缺失」报告闸（首 3 条逐条，之后每 5s 一条；键与窗口集中在上面三个常量）。</summary>
    /// <param name="suppressed">本条落盘时被抑制的累计条数（不含本条）。</param>
    /// <returns>true ⇒ 本条应落盘。</returns>
    public static bool TryEmitSkippedReport(out long suppressed)
        => ShouldEmitBurstThenWindow(SkippedReportKey, SkippedReportBurst, SkippedReportMs, null, out suppressed);
}

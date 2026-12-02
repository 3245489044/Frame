#nullable enable

using System;
using System.Collections.Generic;
using Modules.Hardware.Graphics;
using Modules.Hardware.Scheduling;

namespace Modules.Frameworks.FrameLink.Pump;

/// <summary>
/// 一卡渲染作业的通用形状：身份（token/域/角色）、尺寸槽（w/h/dpi）与跨边界请求载荷。
/// <para>本接口只回答「这卡是谁、多大、要发什么」，不回答「怎么画」——请求的构造属宿主领域。</para>
/// </summary>
/// <typeparam name="TRequest">跨边界请求（宿主类型）。</typeparam>
public interface IFrameBeatJob<out TRequest>
{
    /// <summary>跨边界请求载荷。</summary>
    TRequest Request { get; }

    /// <summary>帧 token（缓存键 / 内容指纹）。</summary>
    string Token { get; }

    /// <summary>内容 token（归因日志用）。</summary>
    string ContentToken { get; }

    /// <summary>缓存域（窗口 id；多窗口不得互相命中）。</summary>
    string Domain { get; }

    /// <summary>限流角色（材质槽等；空 = 不区分）。</summary>
    string Role { get; }

    /// <summary>渲染目标宽（像素）。</summary>
    int PixelWidth { get; }

    /// <summary>渲染目标高（像素）。</summary>
    int PixelHeight { get; }

    /// <summary>DPI（尺寸槽身份的一部分）。</summary>
    int Dpi { get; }

    /// <summary>
    /// 提交优先级（同一尺寸槽内先取高值；默认 0）。
    /// <para>只影响本拍准入顺序，不参与缓存键/帧身份：玻璃槽缺面会连锁把整槽降为实心，
    /// 必须比普通卡更早拿到本拍额度。</para>
    /// </summary>
    int Priority => 0;

    /// <summary>
    /// 生产者身份（卡级、跨拍稳定；默认空 = 旧调用方，沿用 token 判等）。
    /// <para>它只用于「帧属于谁」与准入分桶，不参与缓存键/内容指纹：内容变化换 token，不换 owner。</para>
    /// </summary>
    string SubjectKey => string.Empty;
}

/// <summary>
/// 跨边界端口（单卡 + 批量）：只回答「提交并取回帧」，不持有缓存/节奏/配对状态。
/// <para>批量缺省实现由宿主提供；<c>null</c> 端口 = 本进程没有引擎通道（显式原因，不静默空位图）。</para>
/// </summary>
public interface IFrameBeatPort<in TRequest, TFrame>
{
    /// <summary>单卡渲染；失败给原因（不得返回「空但成功」）。</summary>
    bool TryRender(TRequest request, out TFrame? frame, out string reason);

    /// <summary>批量渲染（与请求同序；单卡失败不影响同批其余卡）。</summary>
    void TryRenderMany(IReadOnlyList<TRequest> requests, TFrame?[] frames, string[] reasons);
}

/// <summary>
/// 一次交付的**像素来源回执**：帧泵已知「这一帧真正的 token 是谁」，把它随结果带回宿主。
/// <para>宿主的交付/缓存/推进都用它回答「这张像素属于哪一次请求」；只给位图会丢失该事实，
/// 迫使调用方用请求规格冒充像素来源。</para>
/// </summary>
/// <param name="RequestToken">本拍请求 token。</param>
/// <param name="FrameToken">产出该像素的帧 token（空 = 引擎未回填/缓存命中无帧）。</param>
/// <param name="FrameSubject">帧回显的生产者身份（空 = 未上报）。</param>
public readonly record struct FrameDeliveryReceipt(
    string RequestToken, string FrameToken, string FrameSubject)
{
    /// <summary>无回执（本拍没有交付像素）。</summary>
    public static readonly FrameDeliveryReceipt None = new(string.Empty, string.Empty, string.Empty);

    /// <summary>像素 token 是否与本拍请求同期（空 token 按兼容语义视为同期）。</summary>
    public bool ClaimsByToken => string.IsNullOrEmpty(FrameToken)
        || string.Equals(RequestToken, FrameToken, StringComparison.Ordinal);

    /// <summary>缓存命中：像素是按本请求 token 精确命中的。</summary>
    public static FrameDeliveryReceipt Cache(string requestToken) => new(requestToken, requestToken, string.Empty);
}

/// <summary>一拍的逐卡结果（像素 + 回执）；两者必须同源，禁止分开两次取。</summary>
/// <typeparam name="TResident">常驻像素类型。</typeparam>
public readonly record struct FrameBeatResult<TResident>(TResident? Pixels, FrameDeliveryReceipt Receipt)
    where TResident : class;

/// <summary>
/// 帧 → 常驻像素的转换（宿主实现；<c>System.Drawing.Bitmap</c> 等载体类型不得进入本工程）。
/// </summary>
public interface IFrameBeatDecoder<in TFrame, TResident>
    where TResident : class, IDisposable
{
    /// <summary>转换一帧；失败给原因（禁半帧）。</summary>
    TResident? Decode(TFrame frame, out string reason);
}

/// <summary>
/// 节奏词表与判据（宿主注入；本工程不内置任何业务词）。
/// </summary>
public interface IFrameBeatPolicy
{
    /// <summary>受控原因码集合。</summary>
    FrameBeatCodes Codes { get; }

    /// <summary>瞬态判据（下一拍再来）。</summary>
    bool IsTransient(string reason);

    /// <summary>取消判据（未完成，不是失败；不得触发回退）。</summary>
    bool IsCanceled(string reason);

    /// <summary>预热判据（首帧/预热停滞；只记「未完成」，不进在途宽限）。</summary>
    bool IsWarming(string reason);
}

/// <summary>
/// 帧泵使用的受控原因码（**值由宿主词表给出**，本工程只要求字段齐全）。
/// </summary>
public sealed record FrameBeatCodes(
    string PortMissing,
    string Cooldown,
    string SlotPaced,
    string QuotaItems,
    string NotReady,
    string Cancelled,
    string DegradeEscalation,
    string NoPixels,
    string EngineFrameMissing,
    string BitmapConversionFailed);

/// <summary>缓存账心跳（读侧投影；字段含义与宿主日志一致）。</summary>
public readonly record struct FrameBeatCacheStats(
    int Requests,
    int Hits,
    int Count,
    long Bytes,
    long RetiredBytes,
    long Evictions,
    long Rejections,
    long PeakBytes,
    long PairRejections,
    long Delivered,
    long NotReady,
    long Rejected,
    long Cancelled,
    double LastFrameMs);

/// <summary>
/// 帧泵出口（宿主实现）：端口状态迁移、降级/待定/取消与心跳。
/// <para>本工程不写日志、不造词：所有文本与阈值在宿主侧。<c>context</c> 是宿主随一拍传入的
/// 不透明载荷（通常为本次调用的日志端口），本工程既不解释也不保存。</para>
/// </summary>
public interface IFrameBeatObserver
{
    /// <summary>端口可用性状态迁移（只在变化时调用）。</summary>
    void PortState(bool missing, int requests, object? context);

    /// <summary>本拍未完成（未就绪/预热）：下一拍再来。</summary>
    void Pending(string reason, string contentToken, object? context);

    /// <summary>降级/失败落账（<paramref name="inFlight"/> = 当前在途键数）。</summary>
    void Degraded(string reason, string contentToken, int inFlight, object? context);

    /// <summary>本拍被外部取消（未完成，不是失败）。</summary>
    void Cancelled(string contentToken, object? context);

    /// <summary>缓存账心跳（低频；是否落盘由宿主决定）。</summary>
    void CacheHeartbeat(in FrameBeatCacheStats stats, object? context);
}

/// <summary>帧泵构造选项（数值一律由宿主显式给出）。</summary>
/// <param name="Retention">帧保留表（容量 + 退役区）。</param>
/// <param name="Delivery">交付账本（冷却/在途/槽额度）。</param>
/// <param name="SubmitItemsPerSlot">端口未提供容量时的每拍每槽回退额度。</param>
/// <param name="BeatLane">车道标签（只用于报告，不切线程）。</param>
/// <param name="CacheHeartbeatMs">缓存心跳最小间隔（0 = 每次 Input 都问 observer，由 observer 自己限频）。</param>
/// <param name="SlotCapacityOf">尺寸槽容量来源（设备侧唯一深度经端口上报）；返回 ≤0 ⇒ 用 <paramref name="SubmitItemsPerSlot"/>。</param>
public sealed record FrameBeatPumpOptions(
    FrameRetentionOptions Retention,
    FrameDeliveryOptions Delivery,
    int SubmitItemsPerSlot,
    string BeatLane = "EngineFrame",
    int CacheHeartbeatMs = 0,
    Func<int, int, int, int>? SlotCapacityOf = null);

/// <summary>相位额度来源：九相位固定序（见 <see cref="FramePhase"/>）。</summary>
public static class FrameBeatQuotas
{
    /// <summary>构造本拍的九相位额度表（下标 = 相位，缺一即启动失败）。</summary>
    public static FramePhaseQuota[] Create(string lane, int submitItems) => new[]
    {
        FramePhaseQuota.Measure(FramePhase.Input, lane),
        FramePhaseQuota.Measure(FramePhase.Simulate, lane),
        FramePhaseQuota.Measure(FramePhase.Derive, lane),
        FramePhaseQuota.Measure(FramePhase.PlanVisibility, lane),
        FramePhaseQuota.Measure(FramePhase.Materialize, lane),
        FramePhaseQuota.Count(FramePhase.Encode, BudgetChannel.EncodeDraw, 0, lane),
        FramePhaseQuota.Measure(FramePhase.Upload, lane),
        FramePhaseQuota.Count(FramePhase.Submit, BudgetChannel.EncodeDraw, submitItems, lane),
        FramePhaseQuota.Measure(FramePhase.Present, lane),
    };
}

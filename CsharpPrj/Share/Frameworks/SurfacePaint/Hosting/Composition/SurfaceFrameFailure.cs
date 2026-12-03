#nullable enable

using System;

namespace Share.SurfacePaint.Hosting;

/// <summary>
/// 帧级中止原因（**封闭枚举**）：只有设备/宿主级失败才允许整帧不交付。
/// <para>单卡失败不是中止原因 —— 单卡异常走 <see cref="SurfaceFrameComposeStatus.Partial"/>，
/// 两条通道（单卡 / 批量）同语义；把单卡异常升级为中止会让「一张卡的 GDI 竞态」否决整窗
/// （ANTI-MACRO-MICRO-CONFUSION）。</para>
/// </summary>
internal enum SurfaceFrameAbortCause
{
    /// <summary>设备级失败（设备丢失/不可用）。</summary>
    DeviceLost,

    /// <summary>宿主不可用（宿主已销毁/未就绪）。</summary>
    HostUnavailable,

    /// <summary>合成被取消（更新代次取代/停机）。</summary>
    ComposeCanceled,

    /// <summary>页场不可用（整帧无承接像素）。</summary>
    PageFieldUnavailable,
}

/// <summary>中止原因的受控码（唯一映射点）：日志与门禁读它，禁在调用点各写一份字符串。</summary>
internal static class SurfaceFrameAbortReason
{
    /// <summary>受控码（kebab-case；与 <c>surface-frame-aborted:</c> 后的首段同形）。</summary>
    /// <param name="cause">中止原因。</param>
    /// <exception cref="ArgumentOutOfRangeException">值不在封闭枚举内（禁默认分支吞新值）。</exception>
    public static string Code(SurfaceFrameAbortCause cause) => cause switch
    {
        SurfaceFrameAbortCause.DeviceLost => "device-lost",
        SurfaceFrameAbortCause.HostUnavailable => "host-unavailable",
        SurfaceFrameAbortCause.ComposeCanceled => "compose-canceled",
        SurfaceFrameAbortCause.PageFieldUnavailable => "page-field-unavailable",
        _ => throw new ArgumentOutOfRangeException(nameof(cause), cause, "未登记的中止原因"),
    };

    /// <summary>是否属于封闭码集（门禁/测试用；新增值必须同时进 <see cref="Code"/>）。</summary>
    /// <param name="code">待判定码。</param>
    public static bool IsClosed(string? code)
        => code is "device-lost" or "host-unavailable" or "compose-canceled" or "page-field-unavailable";
}

/// <summary>
/// 单卡合成失败事实（**唯一失败载体**）：阶段/卡/槽/异常类型/消息/栈。
/// <para>为什么必须结构化：此前失败只拼进一条自由文本，`surface.refresh.failed` 里只剩
/// 「类型: 消息」，栈与阶段在一次包装后丢失 ⇒ 归因只能靠猜（ANTI-SILENT-OMISSION 的形态）。
/// 本类型同时供 Partial 原因文本与逐卡诊断日志使用，禁在两处各拼一次字符串。</para>
/// </summary>
internal sealed record SurfaceFrameCardFailure(
    string Stage,
    string CardKey,
    string Slot,
    string ErrorType,
    string Message,
    string? Stack)
{
    /// <summary>单卡失败原因前缀（Partial 的 Reason 载体；**不得**出现在 <c>surface-frame-aborted</c> 实参里）。</summary>
    public const string PartialPrefix = "surface-card-compose-failed";

    /// <summary>单卡通道阶段码。</summary>
    public const string StageCardLoop = "card-loop";

    /// <summary>批量通道阶段码（与单卡同语义，仅归因落点不同）。</summary>
    public const string StageBatch = "batch";

    /// <summary>从异常捕获失败事实（栈只在这里取一次）。</summary>
    /// <param name="stage">失败阶段（<see cref="StageCardLoop"/> / <see cref="StageBatch"/>）。</param>
    /// <param name="cardKey">卡键。</param>
    /// <param name="slot">材质槽。</param>
    /// <param name="ex">异常。</param>
    public static SurfaceFrameCardFailure Capture(string stage, string cardKey, string slot, Exception ex)
        => new(stage, cardKey, slot, ex.GetType().Name, ex.Message, ex.StackTrace);

    /// <summary>Partial 原因文本（与单卡/批量两条通道共用；形状固定，禁各自拼）。</summary>
    public string ToReasonText()
        => PartialPrefix + ": card=" + CardKey + " slot=" + Slot + ": " + ErrorType + ": " + Message;

    /// <summary>诊断日志去重键（同卡同阶段同异常类型 ⇒ 一个键；窗口内首帧带栈）。</summary>
    public string LogKey => Stage + "|" + CardKey + "|" + Slot + "|" + ErrorType;
}

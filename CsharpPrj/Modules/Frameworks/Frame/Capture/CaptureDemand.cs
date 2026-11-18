#nullable enable

using System;

namespace Modules.Frameworks.Frame.Capture;

/// <summary>
/// 采集需求位标志（**域无关**）：一次采集要向来源索取哪些产物。
/// <para>
/// 需求是**请求里的数据字段**，不是第二个方法：面类型（面板/按钮/列表/描边/浮层）的差异不进 API，
/// 只进请求数据行。新增一种产物 = 增一个位，不改 <see cref="ICaptureSource{TFrame}"/>。
/// </para>
/// <para>
/// <see cref="Diagnostics"/> 只要求附带结构事实（计数/原因码/差值），不要求额外像素：
/// 诊断与像素分账，避免「为了看病多采一遍」（同一区分力重复执行）。
/// </para>
/// </summary>
[Flags]
public enum CaptureDemand
{
    /// <summary>不索取任何产物（只推进状态；调用方须能解释为何仍调用）。</summary>
    None = 0,

    /// <summary>页场/基底纹理（低频背景层）。</summary>
    PageField = 1 << 0,

    /// <summary>逐主体样本（τ / tint / 位移 / 平均色）。</summary>
    Samples = 1 << 1,

    /// <summary>整窗像素块（逐像素 alpha 的唯一可用形态）。</summary>
    Tiles = 1 << 2,

    /// <summary>结构事实（计数/原因码/差值），不含额外像素。</summary>
    Diagnostics = 1 << 3,
}

/// <summary>位标志判定（唯一实现：别处再写一份 <c>(demand &amp; flag) == flag</c> 即第二真值）。</summary>
public static class CaptureDemandExtensions
{
    /// <summary>是否包含指定需求位（<see cref="CaptureDemand.None"/> 恒为 true）。</summary>
    /// <param name="demand">需求集合。</param>
    /// <param name="flag">被查询的位。</param>
    public static bool Has(this CaptureDemand demand, CaptureDemand flag)
        => (demand & flag) == flag;
}

#nullable enable

using System.Diagnostics.CodeAnalysis;

namespace Modules.Frameworks.Frame.Capture;

/// <summary>
/// 采集来源（**域无关的唯一入口**）：一次调用产出一帧采集结果，或给出显式失败原因。
/// <para>
/// 为什么只有一个方法：把「采集间隔 / 切片推进 / 退休 / 采样差分」留在内核，
/// 来源只回答「这一拍我能不能给出一帧」；载体差异（WM_PRINT / HTML 抓取 / 诊断探针）
/// 落在一个实现类里，不进调用面。
/// </para>
/// <para>
/// 失败纪律：<c>false</c> 时 <paramref name="reason"/> 必须非空（受控原因码），
/// 成功时为空串；调用方不得用默认值/上一帧伪造本次结果（<c>AX.NoSilentOutlet</c>）。
/// </para>
/// </summary>
/// <typeparam name="TFrame">来源帧类型（内核不解释其内容）。</typeparam>
public interface ICaptureSource<TFrame>
{
    /// <summary>
    /// 尝试采集一帧。
    /// </summary>
    /// <param name="demand">本次需求位（来源可按需少产，但少产必须在 <paramref name="reason"/> 或帧自身事实里可见）。</param>
    /// <param name="frame">成功时的帧；失败时为默认值（不得读）。</param>
    /// <param name="reason">失败原因码（成功时为空串，不得为 null）。</param>
    /// <returns>是否产出可用帧。</returns>
    bool TryCapture(
        CaptureDemand demand,
        [MaybeNullWhen(false)] out TFrame frame,
        out string reason);
}

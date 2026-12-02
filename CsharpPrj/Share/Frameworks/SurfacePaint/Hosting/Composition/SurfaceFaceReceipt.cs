#nullable enable

using System;

namespace Share.SurfacePaint.Hosting;

/// <summary>卡面像素的来源类别（回执的来源轴；与「请求规格」无关）。</summary>
public enum SurfaceFacePixelSource
{
    /// <summary>本拍没有像素（缺面/未提交/失败）。</summary>
    None = 0,

    /// <summary>后端未上报像素令牌（CPU 算路 / 旧实现）：按内容等价处理，不视为滞后。</summary>
    Unreported = 1,

    /// <summary>像素令牌与本拍请求令牌同期（真实本拍产物）。</summary>
    Current = 2,

    /// <summary>像素来自同一张卡上一拍的提交（异步回读，屏上滞后一拍）。</summary>
    Previous = 3,
}

/// <summary>
/// 卡面回执（**像素来源的一等事实**）：回答「这张面由哪一次请求渲染」，而不是「本拍请求什么规格」。
/// <para>为什么必须单列：引擎回读是异步 FIFO，<c>TryRender</c> 返回的位图可能属于上一拍；
/// 只有帧自带令牌能区分「本拍兑现」与「上一拍像素」。此前用请求规格反推兑现等级，
/// 会在「请求已带玻璃、屏上仍是无玻璃面」时误判为已达成。</para>
/// <para>语义边界：<see cref="Previous"/> 仍是**可用像素**（可以上屏），只是它还没赶上本拍请求；
/// 因此帧推进据此继续造拍，而缓存不得把它登记为本拍请求的产物。</para>
/// </summary>
/// <param name="RequestToken">本拍请求的内容令牌（空 = 未请求引擎）。</param>
/// <param name="PixelToken">产出像素的那一帧自带令牌（空 = 未上报）。</param>
/// <param name="Owner">像素归属的卡（帧回显的 subject；空 = 未上报）。</param>
/// <param name="Source">来源类别（唯一判据）。</param>
public readonly record struct SurfaceFaceReceipt(
    string RequestToken,
    string PixelToken,
    string Owner,
    SurfaceFacePixelSource Source)
{
    /// <summary>无回执（没有像素或未调用后端）。</summary>
    public static readonly SurfaceFaceReceipt None =
        new(string.Empty, string.Empty, string.Empty, SurfaceFacePixelSource.None);

    /// <summary>本拍是否有可上屏像素。</summary>
    public bool HasPixels => Source != SurfaceFacePixelSource.None;

    /// <summary>像素是否已赶上本拍请求（<see cref="SurfaceFacePixelSource.Previous"/> 之外都算）。</summary>
    public bool IsCurrent => Source is SurfaceFacePixelSource.Current
        or SurfaceFacePixelSource.Unreported;

    /// <summary>本拍像素来自上一拍提交（异步回读滞后）。</summary>
    public bool IsPrevious => Source == SurfaceFacePixelSource.Previous;

    /// <summary>后端未上报令牌的兼容构造（按内容等价处理）。</summary>
    public static SurfaceFaceReceipt Unreported(string requestToken)
        => new(requestToken, requestToken, string.Empty, SurfaceFacePixelSource.Unreported);

    /// <summary>CPU 算路回执：像素由本拍算路产出，令牌即请求令牌。</summary>
    public static SurfaceFaceReceipt Cpu(string requestToken)
        => new(requestToken, requestToken, string.Empty, SurfaceFacePixelSource.Current);

    /// <summary>日志/落盘用的受控词（终局验收直接读它）。</summary>
    public string Token => Source switch
    {
        SurfaceFacePixelSource.Current => "current",
        SurfaceFacePixelSource.Unreported => "unreported",
        SurfaceFacePixelSource.Previous => "previous",
        _ => "none",
    };
}

#nullable enable

using System.Threading;
using Modules.Hardware.Scheduling;

namespace Share.SurfacePaint.Engine;

/// <summary>
/// 一拍帧泵账（**所有权 = 这一拍**）：合成入口开拍，帧泵在任意线程回填，刷新线程读取。
/// <para>为什么不是线程静态：合成在车道线程、读取在刷新线程；线程静态字段让读者永远拿到本线程的空值，
/// 于是「泵跑过」被写成 <c>source=none</c>——判据在说谎。本对象以**引用**跨线程交接，
/// 读写双方不要求同线程，也不依赖线程亲和性。</para>
/// <para>语义：<see cref="Report"/> 为 null ⇒ **本拍泵没有结账**；读取方不得回落到上一拍的报告。</para>
/// </summary>
public sealed class SurfaceFrameBeatAccount
{
    private FrameReport? _report;

    /// <summary>本拍泵报告（null = 本拍泵未结账）。</summary>
    public FrameReport? Report => Volatile.Read(ref _report);

    /// <summary>回填本拍泵报告（唯一写点 = 帧泵一拍结束时）。</summary>
    public void Publish(FrameReport report) => Volatile.Write(ref _report, report);
}

/// <summary>
/// 当前拍的账槽：每进入一次合成就换一个新的 <see cref="SurfaceFrameBeatAccount"/>，
/// 「上一拍的账」因此在结构上不可能被当成「本拍的账」读出。
/// </summary>
public static class SurfaceFrameBeatAccounts
{
    private static SurfaceFrameBeatAccount _current = new();

    /// <summary>开新的一拍（作废上一拍的账；<c>none</c> 因此只表示本拍真的没跑）。</summary>
    public static SurfaceFrameBeatAccount Begin()
    {
        var next = new SurfaceFrameBeatAccount();
        Volatile.Write(ref _current, next);
        return next;
    }

    /// <summary>当前拍账槽（读写都经它，不另行缓存）。</summary>
    public static SurfaceFrameBeatAccount Current => Volatile.Read(ref _current);
}

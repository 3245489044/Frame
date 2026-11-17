#nullable enable

using System;
using System.Threading;
using UiBackend;

namespace Share.SurfacePaint.Hosting;

/// <summary>
/// 帧级装配事实（一帧一个实例）：后端在帧入口**定稿**，逐卡只读该值；任何一卡换后端
/// 都必须记进本实例，作为「同帧两套公式」的可判证据（B3 / D-05 / E-07）。
/// <para>为什么必须有载体：旧实现把后端选择藏在逐卡分支里（前序卡未就绪 ⇒ 余下卡改走 CPU），
/// 于是同一帧的上半截用引擎高光、下半截用 CPU 高光，观感跳变且无任何计数能指认。</para>
/// </summary>
public sealed class SurfaceFrameAssembly
{
    private int _fallbacks;
    private int _backendSwitches;

    internal SurfaceFrameAssembly(SurfaceBackendKind backend, string windowId)
    {
        Backend = backend;
        WindowId = windowId;
    }

    /// <summary>本帧定稿的后端（全帧唯一）。</summary>
    public SurfaceBackendKind Backend { get; }

    /// <summary>窗口 id（日志/归因用）。</summary>
    public string WindowId { get; }

    /// <summary>本帧发生「引擎未给出面、按既有口径降级」的卡数（含原因码，见降级表）。</summary>
    public int Fallbacks => Volatile.Read(ref _fallbacks);

    /// <summary>本帧发生「后端与帧入口不一致」的卡数（判据要求 0）。</summary>
    public int BackendSwitches => Volatile.Read(ref _backendSwitches);

    /// <summary>本帧是否单后端（判据：<c>BackendSwitches == 0</c>）。</summary>
    public bool IsSingleBackend => Volatile.Read(ref _backendSwitches) == 0;

    /// <summary>记一张卡的降级（引擎未给面；原因码由调用方同时写入降级表）。</summary>
    public void NoteFallback() => Interlocked.Increment(ref _fallbacks);

    /// <summary>记一次帧内后端切换（判据载体；非 0 ⇒ 帧内两套公式）。</summary>
    public void NoteBackendSwitch()
    {
        Interlocked.Increment(ref _backendSwitches);
        SurfaceFrameAssembler.NoteBackendSwitchObserved();
    }
}

/// <summary>
/// 单帧装配入口（**帧级后端的唯一口径**）：一次帧 = 一次后端定稿 + 一份装配事实。
/// <para>未落地项（本批明确不做）：卡面缓存键四元组（卡键 + 期望面尺寸 + 光签名 + 合成模式）。
/// 现有帧管线没有卡面缓存消费者（每帧重建卡面），先建键只会得到零读点的死值；
/// 待缓存落地时由本类扩展，判据见实施记录「未完成项」。</para>
/// </summary>
public static class SurfaceFrameAssembler
{
    private static long _frames;
    private static long _framesWithBackendSwitch;

    /// <summary>已装配帧数（进程级累计）。</summary>
    public static long Frames => Interlocked.Read(ref _frames);

    /// <summary>发生帧内后端切换的帧数（判据要求 0；进程级累计）。</summary>
    public static long FramesWithBackendSwitch => Interlocked.Read(ref _framesWithBackendSwitch);

    /// <summary>帧入口：定稿本帧后端并开一份装配事实。</summary>
    /// <param name="backend">帧入口选定的后端（本帧唯一）。</param>
    /// <param name="windowId">窗口 id。</param>
    public static SurfaceFrameAssembly Begin(SurfaceBackendKind backend, string? windowId)
    {
        Interlocked.Increment(ref _frames);
        return new SurfaceFrameAssembly(backend, windowId ?? string.Empty);
    }

    /// <summary>帧内后端切换的进程级账（由 <see cref="SurfaceFrameAssembly.NoteBackendSwitch"/> 单写）。</summary>
    internal static void NoteBackendSwitchObserved() => Interlocked.Increment(ref _framesWithBackendSwitch);
}

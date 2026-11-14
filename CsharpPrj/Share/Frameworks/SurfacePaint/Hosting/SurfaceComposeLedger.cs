#nullable enable

using System;
using Share.Conversation.Rendering.Surface.Contract;

namespace Share.SurfacePaint.Hosting;

/// <summary>
/// 合成入口的记账账本：**每一次进入 <c>SurfaceFrameComposer.Compose</c> 都必然落进且只落进一个出口**。
/// <para>本类是 <see cref="SurfaceFrameLedger"/> 在「合成段」上的**只读视图**：计数不再自己维护第二份，
/// 入口计数放在第一句（<see cref="Enter"/>），出口由 <see cref="SurfaceComposeTicket.Dispose"/> 兜底，
/// 因此不变式 <c>Entries == Composed + Skipped + Aborted</c> 恒成立（同一事实一个写者）。</para>
/// </summary>
public static class SurfaceComposeLedger
{
    /// <summary>本进程开帧次数（含未记账即退出）。</summary>
    public static long Entries => SurfaceFrameLedger.Snapshot().Started;

    /// <summary>本进程实际执行完整合成的次数（入口前置闸之后）。</summary>
    public static long Composed => SurfaceFrameLedger.Snapshot().Composed;

    /// <summary>本进程被前置闸判定「输入未变」而跳过的次数。</summary>
    public static long Skipped => SurfaceFrameLedger.Snapshot().Skipped;

    /// <summary>本进程进入入口但未到达任何记账点即退出的次数（异常/提前返回）。</summary>
    public static long Aborted => SurfaceFrameLedger.Snapshot().Aborted;

    /// <summary>登记一次进入（调用方必须配 <c>using</c> 使用，出口由票据兜底）。</summary>
    public static SurfaceComposeTicket Enter() => new(SurfaceFrameLedger.Begin());
}

/// <summary>
/// 一次合成入口的出口票据：<see cref="Composed"/> / <see cref="Skipped"/> 显式记账，
/// <see cref="Dispose"/> 兜底记「异常退出」（只认第一次出口）。
/// </summary>
public struct SurfaceComposeTicket : IDisposable
{
    private readonly SurfaceFrameId _id;
    private bool _closed;

    /// <summary>绑定一帧。</summary>
    /// <param name="id">帧 id。</param>
    public SurfaceComposeTicket(SurfaceFrameId id)
    {
        _id = id;
        _closed = false;
    }

    /// <summary>本拍实际执行了完整合成。</summary>
    public void Composed()
    {
        if (!Close()) return;
        SurfaceFrameLedger.ComposeComposed(_id);
    }

    /// <summary>本拍被前置闸跳过。</summary>
    public void Skipped()
    {
        if (!Close()) return;
        SurfaceFrameLedger.ComposeSkipped(_id);
    }

    /// <summary>未标记就退出（异常/提前返回）⇒ 记 Aborted，保证「进入必被记账」。</summary>
    public void Dispose()
    {
        if (!Close()) return;
        SurfaceFrameLedger.ComposeAborted(_id);
    }

    private bool Close()
    {
        if (_closed) return false;
        _closed = true;
        return true;
    }
}


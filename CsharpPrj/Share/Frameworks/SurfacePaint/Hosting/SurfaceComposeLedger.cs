#nullable enable

using System;
using System.Threading;

namespace Share.SurfacePaint.Hosting;

/// <summary>
/// 合成入口的记账账本：**每一次进入 <c>SurfaceFrameComposer.Compose</c> 都必然落进且只落进一个出口**。
/// <para>旧口径的两个计数（<c>composeCalls</c> / <c>composeSkips</c>）都在入口内部的某一处分段自增，
/// 位于可能抛异常的调用之后 ⇒ 「被调用过但没记账」与「一次都没被调用」在健康面上同形。
/// 本账本把入口计数放在第一句（<see cref="Enter"/>），出口由 <see cref="SurfaceComposeTicket.Dispose"/>
/// 兜底（<c>using</c> 保证覆盖正常返回、提前返回与异常三条路径），因此不变式
/// <c>Entries == Composed + Skipped + Aborted</c> 恒成立；<c>Composed == 0 ∧ Skipped == 0 ∧ Entries &gt; 0</c>
/// 就是「进入后未到任何记账点」的**可判**判据。</para>
/// </summary>
public static class SurfaceComposeLedger
{
    private static long _entries;
    private static long _composed;
    private static long _skipped;
    private static long _aborted;

    /// <summary>本进程进入合成入口的次数（含未记账即退出）。</summary>
    public static long Entries => Interlocked.Read(ref _entries);

    /// <summary>本进程实际执行完整合成的次数（入口前置闸之后）。</summary>
    public static long Composed => Interlocked.Read(ref _composed);

    /// <summary>本进程被前置闸判定「输入未变」而跳过的次数。</summary>
    public static long Skipped => Interlocked.Read(ref _skipped);

    /// <summary>本进程进入入口但未到达任何记账点即退出的次数（异常/提前返回）。</summary>
    public static long Aborted => Interlocked.Read(ref _aborted);

    /// <summary>登记一次进入（调用方必须配 <c>using</c> 使用，出口由票据兜底）。</summary>
    public static SurfaceComposeTicket Enter()
    {
        Interlocked.Increment(ref _entries);
        return default;
    }

    internal static void RecordComposed() => Interlocked.Increment(ref _composed);

    internal static void RecordSkipped() => Interlocked.Increment(ref _skipped);

    internal static void RecordAborted() => Interlocked.Increment(ref _aborted);
}

/// <summary>
/// 一次合成入口的出口票据：<see cref="Composed"/> / <see cref="Skipped"/> 显式记账，
/// <see cref="Dispose"/> 兜底记 <see cref="SurfaceComposeLedger.Aborted"/>（只认第一次出口）。
/// </summary>
public struct SurfaceComposeTicket : IDisposable
{
    private bool _closed;

    /// <summary>本拍实际执行了完整合成（替代旧 <c>Interlocked.Increment(ref _composeCalls)</c>）。</summary>
    public void Composed()
    {
        if (!Close()) return;
        SurfaceComposeLedger.RecordComposed();
    }

    /// <summary>本拍被前置闸跳过（旧 <c>_composeSkips</c> 的唯一自增点迁移到这里）。</summary>
    public void Skipped()
    {
        if (!Close()) return;
        SurfaceComposeLedger.RecordSkipped();
    }

    /// <summary>未标记就退出（异常/提前返回）⇒ 记 Aborted，保证「进入必被记账」。</summary>
    public void Dispose()
    {
        if (!Close()) return;
        SurfaceComposeLedger.RecordAborted();
    }

    private bool Close()
    {
        if (_closed) return false;
        _closed = true;
        return true;
    }
}

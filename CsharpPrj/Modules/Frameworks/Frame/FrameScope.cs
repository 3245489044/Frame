#nullable enable

using System;

namespace Modules.Frameworks.Frame;

/// <summary>
/// 一帧的作用域票据：绑定帧 id，全部出口委托账本记账（票据自身不记账）。
/// <para>故意是 readonly struct 且不持有「已关闭」位：<c>using var</c> 的变量只读，
/// 结构体上的可变字段会静默作用于副本，幂等只能由账本按 id 单一判定。</para>
/// </summary>
public readonly struct FrameScope : IDisposable
{
    /// <summary>绑定的帧 id。</summary>
    public FrameId Id { get; }

    internal FrameScope(in FrameId id) => Id = id;

    /// <summary>出口：完整合成（裁决留空 ⇒ 计入未记裁决）。</summary>
    public void Composed() => FrameLedger.Composed(Id);

    /// <summary>出口 + 裁决：先记出口再记裁决，保证裁决只落在已出口的帧上。</summary>
    /// <param name="verdict">出口裁决。</param>
    public void Composed(OutletVerdict verdict)
    {
        FrameLedger.Composed(Id);
        FrameLedger.Record(Id, verdict);
    }

    /// <summary>出口：输入等价跳过。</summary>
    /// <param name="reasonIndex">域侧原因下标（-1 = 未归因）。</param>
    public void Skipped(int reasonIndex = -1) => FrameLedger.Skipped(Id, reasonIndex);

    /// <summary>记一次阻断（下标 = 域侧类别值）。</summary>
    /// <param name="index">域侧类别下标。</param>
    public void Blocked(int index) => FrameLedger.BlockedBy(Id, index);

    /// <summary>记一次阶段合成（下标 = 域侧阶段值）。</summary>
    /// <param name="index">域侧阶段下标。</param>
    public void Stage(int index) => FrameLedger.StageComposed(Id, index);

    /// <summary>兜底出口：未显式出口则记「未记账退出」，已出口则不动。</summary>
    public void Dispose() => FrameLedger.AbortIfOpen(Id);
}

using System;
using System.Collections.Generic;

namespace Share.EditSurface;

/// <summary>事务账目条目（每次提交一条；拒绝亦入账，供复算「试过什么」）。</summary>
public sealed record EditSurfaceTransactionEntry(
    string Status,
    string BaseDigest,
    int TotalOps,
    int CompletedOps,
    IReadOnlyList<string> FaultCodes);

/// <summary>
/// 事务账本（只追加）：<see cref="EditSurfaceWriter"/> 是唯一写入者。
/// <para>纪律：拒绝/部分成功同样入账；账目字段 = 结构事实（状态 + 计数 + 原因码），非叙述。</para>
/// </summary>
public sealed class EditSurfaceTransactionLedger
{
    private readonly List<EditSurfaceTransactionEntry> _entries = new();

    /// <summary>全部条目（追加序）。</summary>
    public IReadOnlyList<EditSurfaceTransactionEntry> Entries => _entries;

    /// <summary>记账（null ⇒ 抛）。</summary>
    public void Record(EditSurfaceTransactionEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        _entries.Add(entry);
    }
}

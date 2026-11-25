using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Feature;

/// <summary>
/// Handler 注册表（按 op 类型 / 域解析）：同一 op 命中多个 handler ⇒ 抛（判据二源）。
/// </summary>
public sealed class FeatureOpHandlerRegistry
{
    private readonly List<IFeatureOpHandler> _handlers = new();

    /// <summary>已注册 handler（注册序）。</summary>
    public IReadOnlyList<IFeatureOpHandler> Handlers => _handlers;

    /// <summary>注册 handler（null ⇒ 抛）。</summary>
    public void Register(IFeatureOpHandler handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        _handlers.Add(handler);
    }

    /// <summary>解析 handler（0 个 ⇒ false；多个 ⇒ 抛）。</summary>
    public bool TryResolve(FeatureOp op, out IFeatureOpHandler handler)
    {
        ArgumentNullException.ThrowIfNull(op);

        IFeatureOpHandler? found = null;
        foreach (var candidate in _handlers)
        {
            if (!candidate.CanHandle(op)) continue;
            if (found is not null)
                throw new InvalidOperationException(FeatureCodes.FacetAmbiguous + ":handler-duplicate:" + op.GetType().Name);

            found = candidate;
        }

        handler = found!;
        return found is not null;
    }
}

/// <summary>事务账目条目（每次提交一条；拒绝亦入账，供复算「试过什么」）。</summary>
public sealed record FeatureTransactionEntry(
    string Status,
    string BaseDigest,
    int TotalOps,
    int CompletedOps,
    IReadOnlyList<string> FaultCodes);

/// <summary>
/// 事务账本（只追加）：<see cref="FeatureWriter"/> 是唯一写入者。
/// <para>纪律：拒绝/部分成功同样入账；账目字段 = 结构事实（状态 + 计数 + 原因码），非叙述。</para>
/// </summary>
public sealed class FeatureTransactionLedger
{
    private readonly List<FeatureTransactionEntry> _entries = new();

    /// <summary>全部条目（追加序）。</summary>
    public IReadOnlyList<FeatureTransactionEntry> Entries => _entries;

    /// <summary>记账（null ⇒ 抛）。</summary>
    public void Record(FeatureTransactionEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        _entries.Add(entry);
    }
}

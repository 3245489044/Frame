using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Feature;

/// <summary>写回回执：成功 / 部分成功 / 拒绝三态（禁「部分成功仍报成功」）。</summary>
/// <para><see cref="Completed"/> + <see cref="Pending"/> 覆盖全部 op；<see cref="Faults"/> 给出原因。</para>
/// <param name="Outputs">本次成功 op 产生的「占位 id → 真实键」映射（加法字段；供幂等重放与就地回填）。</param>
public sealed record FeatureReceipt(
    string Status,
    IReadOnlyList<FeatureOp> Completed,
    IReadOnlyList<FeatureOp> Pending,
    IReadOnlyList<FeatureFault> Faults,
    IReadOnlyDictionary<string, string>? Outputs = null)
{
    /// <summary>全部成功。</summary>
    public const string OkStatus = "ok";

    /// <summary>部分成功（中途失败，剩余进 Pending）。</summary>
    public const string PartialStatus = "partial";

    /// <summary>拒绝（未执行任何 op：摘要过期 / handler 不可解析）。</summary>
    public const string RejectedStatus = "rejected";

    /// <summary>是否全部成功。</summary>
    public bool IsOk => string.Equals(Status, OkStatus, StringComparison.Ordinal);
}

/// <summary>
/// 功能写者（<c>ApplyAsync</c> 唯一定义点）：唯一事务入口。
/// <para>顺序：全量校验（digest + handler 可解析）→ 顺序执行 → 任一失败即停 → 回执 Completed/Pending/Fault。</para>
/// <para>纪律：内核不认识域字符串；底层写单点只在 handler 实现内调用。本循环不是执行框架（无重试/超时/分支）。</para>
/// </summary>
public sealed class FeatureWriter
{
    private readonly FeatureOpHandlerRegistry _handlers;
    private readonly FeatureTransactionLedger? _ledger;

    /// <summary>构造：handler 注册表必填，账本可选。</summary>
    public FeatureWriter(FeatureOpHandlerRegistry handlers, FeatureTransactionLedger? ledger = null)
    {
        _handlers = handlers ?? throw new ArgumentNullException(nameof(handlers));
        _ledger = ledger;
    }

    /// <summary>执行写计划。</summary>
    public async Task<FeatureReceipt> ApplyAsync(
        FeaturePlan plan,
        string? expectedBaseDigest,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(plan);

        var ops = plan.Ops ?? Array.Empty<FeatureOp>();

        if (string.IsNullOrWhiteSpace(expectedBaseDigest)
            || !string.Equals(expectedBaseDigest, plan.BaseDigest, StringComparison.Ordinal))
        {
            return Record(new FeatureReceipt(
                FeatureReceipt.RejectedStatus,
                Array.Empty<FeatureOp>(),
                ops,
                new[] { new FeatureFault(FeatureCodes.BaseDigestStale, expectedBaseDigest ?? string.Empty, string.Empty, null) }),
                plan.BaseDigest);
        }

        var resolvers = new List<IFeatureOpHandler>(ops.Count);
        foreach (var op in ops)
        {
            if (op is null || !_handlers.TryResolve(op, out var handler))
            {
                return Record(new FeatureReceipt(
                    FeatureReceipt.RejectedStatus,
                    Array.Empty<FeatureOp>(),
                    ops,
                    new[]
                    {
                        new FeatureFault(
                            FeatureCodes.FacetUnknown,
                            op is null ? "null-op" : op.GetType().Name,
                            op?.BlockId ?? string.Empty,
                            op?.FacetId),
                    }),
                    plan.BaseDigest);
            }

            resolvers.Add(handler);
        }

        var completed = new List<FeatureOp>(ops.Count);
        var outputs = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var i = 0; i < ops.Count; i++)
        {
            ct.ThrowIfCancellationRequested();

            var result = await resolvers[i].ApplyAsync(ops[i], ct).ConfigureAwait(false);
            if (result.Ok)
            {
                completed.Add(ops[i]);
                // 占位 id → 真实键：部分成功后重放不再重复新增（幂等面 = 回执字段）。
                if (!string.IsNullOrWhiteSpace(result.OutputKey)) outputs[ops[i].BlockId] = result.OutputKey!;
                continue;
            }

            var pending = new List<FeatureOp>(ops.Count - i - 1);
            for (var j = i + 1; j < ops.Count; j++) pending.Add(ops[j]);

            return Record(new FeatureReceipt(
                FeatureReceipt.PartialStatus,
                completed,
                pending,
                new[]
                {
                    new FeatureFault(
                        FeatureCodes.TransactionPartial,
                        result.Reason ?? FeatureCodes.TransactionPartial,
                        ops[i].BlockId,
                        ops[i].FacetId),
                },
                outputs.Count == 0 ? null : outputs),
                plan.BaseDigest);
        }

        return Record(new FeatureReceipt(
            FeatureReceipt.OkStatus,
            completed,
            Array.Empty<FeatureOp>(),
            Array.Empty<FeatureFault>(),
            outputs.Count == 0 ? null : outputs),
            plan.BaseDigest);
    }

    private FeatureReceipt Record(FeatureReceipt receipt, string baseDigest)
    {
        _ledger?.Record(new FeatureTransactionEntry(
            receipt.Status,
            baseDigest ?? string.Empty,
            receipt.Completed.Count + receipt.Pending.Count,
            receipt.Completed.Count,
            CodesOf(receipt.Faults)));

        return receipt;
    }

    private static IReadOnlyList<string> CodesOf(IReadOnlyList<FeatureFault> faults)
    {
        if (faults.Count == 0) return Array.Empty<string>();

        var codes = new List<string>(faults.Count);
        foreach (var fault in faults) codes.Add(fault.Code);
        return codes;
    }
}

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Share.EditSurface;

/// <summary>
/// 写回回执：成功 / 部分成功 / 拒绝三态（禁「部分成功仍报成功」）。
/// <para><see cref="Completed"/> + <see cref="Pending"/> 覆盖全部 op；<see cref="Faults"/> 给出原因。</para>
/// </summary>
public sealed record EditSurfaceWriteReceipt(
    string Status,
    IReadOnlyList<EditOp> Completed,
    IReadOnlyList<EditOp> Pending,
    IReadOnlyList<EditFault> Faults)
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
/// 编辑面写者（<c>ApplyAsync</c> 唯一定义点）：唯一事务入口。
/// <para>顺序：全量校验（digest + handler 可解析）→ 顺序执行 → 任一失败即停 → 回执 Completed/Pending/Fault。</para>
/// <para>纪律：Frame 不认识域字符串；底层写单点只在 handler 实现内调用。</para>
/// </summary>
public sealed class EditSurfaceWriter
{
    private readonly EditOpHandlerRegistry _handlers;
    private readonly EditSurfaceTransactionLedger? _ledger;

    /// <summary>构造：handler 注册表必填，账本可选。</summary>
    public EditSurfaceWriter(EditOpHandlerRegistry handlers, EditSurfaceTransactionLedger? ledger = null)
    {
        _handlers = handlers ?? throw new ArgumentNullException(nameof(handlers));
        _ledger = ledger;
    }

    /// <summary>执行写计划。</summary>
    public async Task<EditSurfaceWriteReceipt> ApplyAsync(
        EditSurfacePlan plan,
        string? expectedBaseDigest,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(plan);

        var ops = plan.Ops ?? Array.Empty<EditOp>();

        if (string.IsNullOrWhiteSpace(expectedBaseDigest)
            || !string.Equals(expectedBaseDigest, plan.BaseDigest, StringComparison.Ordinal))
        {
            return Record(new EditSurfaceWriteReceipt(
                EditSurfaceWriteReceipt.RejectedStatus,
                Array.Empty<EditOp>(),
                ops,
                new[] { new EditFault(EditSurfaceCodes.BaseDigestStale, expectedBaseDigest ?? string.Empty, string.Empty, null) }),
                plan.BaseDigest);
        }

        var resolvers = new List<IEditOpHandler>(ops.Count);
        foreach (var op in ops)
        {
            if (op is null || !_handlers.TryResolve(op, out var handler))
            {
                return Record(new EditSurfaceWriteReceipt(
                    EditSurfaceWriteReceipt.RejectedStatus,
                    Array.Empty<EditOp>(),
                    ops,
                    new[]
                    {
                        new EditFault(
                            EditSurfaceCodes.FacetUnknown,
                            op is null ? "null-op" : op.GetType().Name,
                            op?.BlockId ?? string.Empty,
                            op?.FacetId),
                    }),
                    plan.BaseDigest);
            }

            resolvers.Add(handler);
        }

        var completed = new List<EditOp>(ops.Count);
        for (var i = 0; i < ops.Count; i++)
        {
            ct.ThrowIfCancellationRequested();

            var result = await resolvers[i].ApplyAsync(ops[i], ct).ConfigureAwait(false);
            if (result.Ok)
            {
                completed.Add(ops[i]);
                continue;
            }

            var pending = new List<EditOp>(ops.Count - i - 1);
            for (var j = i + 1; j < ops.Count; j++) pending.Add(ops[j]);

            return Record(new EditSurfaceWriteReceipt(
                EditSurfaceWriteReceipt.PartialStatus,
                completed,
                pending,
                new[]
                {
                    new EditFault(
                        EditSurfaceCodes.TransactionPartial,
                        result.Reason ?? EditSurfaceCodes.TransactionPartial,
                        ops[i].BlockId,
                        ops[i].FacetId),
                }),
                plan.BaseDigest);
        }

        return Record(new EditSurfaceWriteReceipt(
            EditSurfaceWriteReceipt.OkStatus,
            completed,
            Array.Empty<EditOp>(),
            Array.Empty<EditFault>()),
            plan.BaseDigest);
    }

    private EditSurfaceWriteReceipt Record(EditSurfaceWriteReceipt receipt, string baseDigest)
    {
        _ledger?.Record(new EditSurfaceTransactionEntry(
            receipt.Status,
            baseDigest ?? string.Empty,
            receipt.Completed.Count + receipt.Pending.Count,
            receipt.Completed.Count,
            CodesOf(receipt.Faults)));

        return receipt;
    }

    private static IReadOnlyList<string> CodesOf(IReadOnlyList<EditFault> faults)
    {
        if (faults.Count == 0) return Array.Empty<string>();

        var codes = new List<string>(faults.Count);
        foreach (var fault in faults) codes.Add(fault.Code);
        return codes;
    }
}

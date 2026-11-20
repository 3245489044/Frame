using Modules.Threading;

namespace Share.Frameworks.Operations;

/// <summary>单条执行结果档（受控三值：成功 / 失败 / 跳过）。</summary>
public enum LedgerResult
{
    Succeeded = 0,
    Failed = 1,
    Skipped = 2,
}

/// <summary>封账后写入（违反「一账本 + 唯一封账点」）。</summary>
public sealed class LedgerSealedException : InvalidOperationException
{
    public LedgerSealedException(string message) : base(message) { }
}

/// <summary>同一 id 二次结账（违反「一事实一写点」）。</summary>
public sealed class LedgerDuplicateEntryException : InvalidOperationException
{
    public LedgerDuplicateEntryException(string message) : base(message) { }
}

/// <summary>
/// 结账条数超过声明上界（三数恒等式会被钳到 0 而假真）。
/// <para>为什么必须抛：<c>Unexecuted</c> 以 0 兜底，若允许无限结账，
/// 「声明 70 / 已执行 90」也会显示平衡（E3 的形态）。</para>
/// </summary>
public sealed class LedgerOverflowException : InvalidOperationException
{
    public LedgerOverflowException(string message) : base(message) { }
}

/// <summary>封账快照（唯一对外读数面）。</summary>
public sealed record ExecutionSnapshot(
    int Declared,
    int Executed,
    int Succeeded,
    int Failed,
    int Skipped,
    int Unexecuted,
    TerminationReason Termination)
{
    /// <summary>三数恒等（可复算判据：声明 = 已执行 + 跳过 + 未执行）。</summary>
    public bool IsBalanced => Declared == Executed + Skipped + Unexecuted;
}

/// <summary>
/// 执行账：一次批/脚本/轮的唯一账本。字段与「声明」真值同源。
/// <para><b>Declared 必须一次冻结</b>（由脚本/计划在 Plan 阶段给出），禁止用 <c>Executed + Skipped</c> 反推，
/// 否则被截断的运行会把「声明」谎报成「已执行」，差集永远为 0（本次事故的 E1/E2）。</para>
/// <para>唯一封账点 <see cref="Seal"/>：此后任何写入抛 <see cref="LedgerSealedException"/>。</para>
/// </summary>
public sealed class ExecutionLedger
{
    private readonly object _gate = new();
    private readonly Dictionary<string, LedgerResult> _entries = new(StringComparer.Ordinal);
    private int _executed;
    private int _succeeded;
    private int _failed;
    private int _skipped;
    private TerminationReason? _termination;

    public ExecutionLedger(int declared)
    {
        if (declared < 0) throw new ArgumentOutOfRangeException(nameof(declared), "声明条数不能为负。");
        Declared = declared;
    }

    /// <summary>声明条数（冻结值）。</summary>
    public int Declared { get; }

    public int Executed { get { lock (_gate) return _executed; } }

    public int Succeeded { get { lock (_gate) return _succeeded; } }

    public int Failed { get { lock (_gate) return _failed; } }

    public int Skipped { get { lock (_gate) return _skipped; } }

    public int Unexecuted
    {
        get
        {
            lock (_gate)
            {
                var remaining = Declared - _executed - _skipped;
                return remaining > 0 ? remaining : 0;
            }
        }
    }

    public bool IsSealed { get { lock (_gate) return _termination is not null; } }

    /// <summary>结账一条：只允许调用一次（同一 id 二次结账即抛）。</summary>
    public void MarkExecuted(string id, LedgerResult result)
    {
        if (string.IsNullOrWhiteSpace(id)) throw new ArgumentException("命令/步骤标识不能为空。", nameof(id));

        lock (_gate)
        {
            ThrowIfSealed("MarkExecuted");
            if (_executed + _skipped >= Declared)
            {
                throw new LedgerOverflowException(
                    $"结账超过声明上界：Declared={Declared}，已结账={_executed + _skipped}，本次 id={id}（禁以 0 兜底伪造三数恒等）。");
            }
            if (!_entries.TryAdd(id, result))
                throw new LedgerDuplicateEntryException($"同一 id 重复结账：{id}（一事实一写点）。");

            if (result == LedgerResult.Skipped)
            {
                // 跳过不是「已执行」：三数恒等要求 声明 = 已执行 + 跳过 + 未执行，重复计数会让恒等式永假。
                _skipped++;
            }
            else
            {
                _executed++;
                switch (result)
                {
                    case LedgerResult.Succeeded: _succeeded++; break;
                    case LedgerResult.Failed: _failed++; break;
                    default: throw new ArgumentOutOfRangeException(nameof(result), result, "未登记的结果档。");
                }
            }
        }
    }

    /// <summary>批量跳过（计划内明确不执行的条目）。</summary>
    public void MarkSkipped(IEnumerable<string> ids)
    {
        ArgumentNullException.ThrowIfNull(ids);
        foreach (var id in ids) MarkExecuted(id, LedgerResult.Skipped);
    }

    /// <summary>
    /// 唯一封账点：自然结束 / 关窗 / 取消都经此。封账后写入非法。
    /// </summary>
    public ExecutionSnapshot Seal(TerminationReason termination)
    {
        if (termination is TerminationReason.None)
            throw new ArgumentOutOfRangeException(nameof(termination), "封账必须给出终止理由（None 不是终态）。");

        lock (_gate)
        {
            ThrowIfSealed("Seal");
            _termination = termination;
            return SnapshotCore(termination);
        }
    }

    /// <summary>封账快照（未封账 ⇒ 抛；禁把活对象当结算依据）。</summary>
    public ExecutionSnapshot SealedSnapshot
    {
        get
        {
            lock (_gate)
            {
                if (_termination is not { } termination)
                    throw new InvalidOperationException("账本尚未封账：SealedSnapshot 不可用（禁读活对象结算）。");
                return SnapshotCore(termination);
            }
        }
    }

    /// <summary>运行期只读投影（仅用于断言/诊断；对外交付必须用 <see cref="SealedSnapshot"/>）。</summary>
    public ExecutionSnapshot Snapshot()
    {
        lock (_gate) return SnapshotCore(_termination ?? TerminationReason.None);
    }

    private ExecutionSnapshot SnapshotCore(TerminationReason termination)
    {
        var remaining = Declared - _executed - _skipped;
        return new ExecutionSnapshot(
            Declared,
            _executed,
            _succeeded,
            _failed,
            _skipped,
            remaining > 0 ? remaining : 0,
            termination);
    }

    private void ThrowIfSealed(string operation)
    {
        if (_termination is { } termination)
            throw new LedgerSealedException($"账本已封账（termination={termination}），禁止再 {operation}。");
    }
}

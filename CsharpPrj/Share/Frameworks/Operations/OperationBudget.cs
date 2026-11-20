using Modules.Threading;

namespace Share.Frameworks.Operations;

/// <summary>
/// 唯一时钟树：一次操作只有一个 deadline 根，子预算 = min(父剩余, 声明值)。
/// <para><b>不新建计时实现</b>：树形预算、取消级联、强制退出、心跳判空闲全部委托
/// <see cref="TerminationScope"/>（<c>Modules.Threading</c>）；本类型只补「子阶段的 trace 与命名」，
/// 以避免第二套时钟（SingleImplementation）。</para>
/// <para>子层禁止再 `new CancellationTokenSource().CancelAfter(...)`：只允许拿 <see cref="Token"/>。</para>
/// </summary>
public sealed class OperationBudget : IDisposable
{
    private readonly TerminationScope _scope;
    private readonly bool _ownsScope;
    private readonly string _origin;
    private readonly TimeSpan _declaredTotal;
    private readonly bool _hasDeadline;
    private readonly List<string> _childStages = new();
    private readonly object _gate = new();
    private bool _disposed;

    private OperationBudget(TerminationScope scope, string origin, TimeSpan declaredTotal, bool hasDeadline, bool ownsScope)
    {
        _scope = scope ?? throw new ArgumentNullException(nameof(scope));
        _origin = string.IsNullOrWhiteSpace(origin) ? "unspecified" : origin;
        _declaredTotal = declaredTotal;
        _hasDeadline = hasDeadline;
        _ownsScope = ownsScope;
    }

    /// <summary>创建进程/批次级预算根（唯一）。</summary>
    public static OperationBudget Root(string owner, TerminationBudget budget, string origin)
    {
        if (string.IsNullOrWhiteSpace(owner)) throw new ArgumentException("预算根属主不能为空。", nameof(owner));

        var scope = TerminationScope.Begin(owner, budget ?? TerminationBudget.Unbounded);
        var total = budget?.Total ?? Timeout.InfiniteTimeSpan;
        var hasDeadline = total != Timeout.InfiniteTimeSpan && total > TimeSpan.Zero;
        return new OperationBudget(scope, origin, hasDeadline ? total : TimeSpan.Zero, hasDeadline, ownsScope: true);
    }

    /// <summary>
    /// 派生子阶段预算：<paramref name="declared"/> 为 null 表示只继承父剩余（不设子上限）。
    /// 子预算 = min(父剩余, declared)（由 <see cref="TerminationScope.CreateChild"/> 保证）。
    /// </summary>
    public OperationBudget Child(string stage, TimeSpan? declared = null)
    {
        if (string.IsNullOrWhiteSpace(stage)) throw new ArgumentException("子阶段名不能为空。", nameof(stage));
        ThrowIfDisposed();

        var childBudget = declared is { } value && value > TimeSpan.Zero
            ? new TerminationBudget(Total: value)
            : TerminationBudget.Unbounded;
        var childScope = _scope.CreateChild(stage, childBudget);

        lock (_gate) _childStages.Add(stage);

        var declaredTotal = declared is { } d && d > TimeSpan.Zero ? d : TimeSpan.Zero;
        return new OperationBudget(childScope, $"{_origin}/{stage}", declaredTotal, declared is not null, ownsScope: true);
    }

    /// <summary>取消令牌（由预算派生；子层唯一可用令牌）。</summary>
    public CancellationToken Token => _scope.Token;

    /// <summary>剩余预算；无 deadline 时为 <see cref="Timeout.InfiniteTimeSpan"/>。</summary>
    public TimeSpan Remaining => _scope.HasDeadline ? _scope.Remaining : Timeout.InfiniteTimeSpan;

    /// <summary>是否存在总预算 deadline。</summary>
    public bool HasDeadline => _scope.HasDeadline;

    /// <summary>已耗尽（无 deadline ⇒ 恒 false，不把「不限」误判成「已超时」）。</summary>
    public bool IsExpired => _scope.HasDeadline && _scope.Remaining <= TimeSpan.Zero;

    /// <summary>真实推进心跳（空转禁止调用；委托既有 TerminationScope 的空闲判据）。</summary>
    public void Beat(string stage) => _scope.Beat(stage);

    /// <summary>强制退出（委托既有终止作用域；不等待被取消方返回）。</summary>
    public bool Terminate(TerminationReason reason, string? evidence = null) => _scope.Terminate(reason, evidence);

    /// <summary>自然完成标记（不取消）。</summary>
    public void Complete() => _scope.Complete();

    /// <summary>底层终止作用域（只读消费：剩余/心跳/终止请求）。</summary>
    public TerminationScope Scope => _scope;

    /// <summary>只读预算投影。</summary>
    public BudgetTrace Snapshot(string? stage = null)
    {
        int childCount;
        lock (_gate) childCount = _childStages.Count;

        return new BudgetTrace(
            RootOwner: _scope.Owner,
            DeclaredTotal: _hasDeadline ? _declaredTotal : TimeSpan.Zero,
            Remaining: _scope.HasDeadline ? _scope.Remaining : TimeSpan.MaxValue,
            HasDeadline: _scope.HasDeadline,
            Expired: _scope.HasDeadline && _scope.Remaining <= TimeSpan.Zero,
            Stage: stage,
            ChildCount: childCount,
            Origin: _origin);
    }

    private void ThrowIfDisposed()
    {
        if (_disposed) throw new ObjectDisposedException(nameof(OperationBudget));
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_ownsScope) _scope.Dispose();
    }
}

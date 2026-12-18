using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Modules.Frameworks.DeclarativeWorkflow;

public delegate ValueTask<WorkflowStepOutcome> WorkflowStepHandler(
    WorkflowStepContext context,
    CancellationToken ct);

/// <summary>
/// 原子 handler/谓词注册表：声明只引用 fn 名，装配期校验全部引用已绑定；
/// 未绑定/重复绑定/replace 语义均显式化。
/// </summary>
public sealed class WorkflowHandlerRegistry
{
    private readonly Dictionary<string, WorkflowStepHandler> _handlers = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Func<WorkflowStepContext, bool>> _predicates = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyCollection<string> HandlerNames => _handlers.Keys;

    public IReadOnlyCollection<string> PredicateNames => _predicates.Keys;

    public WorkflowHandlerRegistry RegisterHandler(string name, WorkflowStepHandler handler)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("handler 名称不能为空", nameof(name));
        ArgumentNullException.ThrowIfNull(handler);
        if (!_handlers.TryAdd(name.Trim(), handler))
            throw new InvalidOperationException($"handler 重复注册：{name}");
        return this;
    }

    public WorkflowHandlerRegistry RegisterPredicate(string name, Func<WorkflowStepContext, bool> predicate)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("predicate 名称不能为空", nameof(name));
        ArgumentNullException.ThrowIfNull(predicate);
        if (!_predicates.TryAdd(name.Trim(), predicate))
            throw new InvalidOperationException($"predicate 重复注册：{name}");
        return this;
    }

    public bool TryGetHandler(string? name, out WorkflowStepHandler? handler)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            handler = null;
            return false;
        }
        return _handlers.TryGetValue(name.Trim(), out handler);
    }

    public bool TryGetPredicate(string? name, out Func<WorkflowStepContext, bool>? predicate)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            predicate = null;
            return false;
        }
        return _predicates.TryGetValue(name.Trim(), out predicate);
    }
}

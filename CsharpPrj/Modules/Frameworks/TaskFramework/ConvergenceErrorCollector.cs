#nullable enable

using System;
using System.Collections.Generic;

namespace Modules.Frameworks.Tasks;

/// <summary>收敛步骤错误收集器：按作用域捕获步骤异常并拼装为单一错误文本，不中断后续步骤。</summary>
public sealed class ConvergenceErrorCollector
{
    private readonly List<string> _errors = new();

    public bool Ok => _errors.Count == 0;

    public IReadOnlyList<string> Errors => _errors;

    public string? Error => _errors.Count == 0 ? null : string.Join(";", _errors);

    public bool Try(string scope, Action action)
    {
        ArgumentNullException.ThrowIfNull(action);
        try
        {
            action();
            return true;
        }
        catch (Exception ex)
        {
            _errors.Add((string.IsNullOrWhiteSpace(scope) ? "step" : scope) + ":" + ex.Message);
            return false;
        }
    }
}

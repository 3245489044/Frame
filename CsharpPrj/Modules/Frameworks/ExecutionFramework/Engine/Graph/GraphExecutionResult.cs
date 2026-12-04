namespace ExecutionFramework.Engine;

public sealed class GraphExecutionResult
{
    public List<StepFailureRecord> FailedSteps { get; } = new();

    public bool HasErrors => FailedSteps.Count > 0;

    public Dictionary<string, object?> Outputs { get; } = new(StringComparer.OrdinalIgnoreCase);

    public object? Value { get; set; }

    public bool IsSuccess => !HasErrors;

    /// <summary>首个真实失败的受控错误码（依赖跳过错误不参与裁决）；旧路径未分类时为 null。</summary>
    public string? ErrorCode => FailedSteps.FirstOrDefault(f => !f.IsDependencyError && f.ErrorCode is not null)?.ErrorCode;

    /// <summary>任一真实实体以取消终态结束；不能用本地化错误文本猜测。</summary>
    public bool IsCancelled => FailedSteps.Any(f => !f.IsDependencyError && f.IsCancelled);

    public void AddFailure(
        string stepName,
        string funcName,
        string error,
        bool isDependencyError = false,
        string? errorCode = null,
        bool isCancelled = false)
    {
        FailedSteps.Add(new StepFailureRecord
        {
            StepName = stepName,
            FuncName = funcName,
            Error = error,
            IsDependencyError = isDependencyError,
            ErrorCode = errorCode,
            IsCancelled = isCancelled
        });
    }

    public void MergeFailures(GraphExecutionResult other)
    {
        if (other is null)
            return;
        FailedSteps.AddRange(other.FailedSteps);
        foreach (var kvp in other.Outputs)
            Outputs[kvp.Key] = kvp.Value;
        Value ??= other.Value;
    }

    public string BuildErrorMessage()
    {
        var realFailures = FailedSteps.Where(f => !f.IsDependencyError).ToList();
        var dependencyErrors = FailedSteps.Where(f => f.IsDependencyError).ToList();

        var parts = new List<string>();
        if (realFailures.Count > 0)
        {
            parts.Add(string.Join("; ",
                realFailures.Select(f => $"[{f.StepName}] {f.Error}")));
        }
        if (dependencyErrors.Count > 0)
        {
            parts.Add($"依赖错误: {string.Join("; ",
                dependencyErrors.Select(f => $"[{f.StepName}] {f.Error}"))}");
        }

        return parts.Count > 0 ? string.Join(" | ", parts) : Value?.ToString() ?? "图执行失败";
    }
}

public sealed class StepFailureRecord
{
    public string StepName { get; set; } = string.Empty;

    public string FuncName { get; set; } = string.Empty;

    public string Error { get; set; } = string.Empty;

    public bool IsDependencyError { get; set; }

    public string? ErrorCode { get; set; }

    public bool IsCancelled { get; set; }
}
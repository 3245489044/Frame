
namespace TConfig;

/// <summary>函数已解析但执行返回失败/取消时的受控异常；保留终态与错误码，禁止调用方把错误 JSON 当成功。</summary>
public class FunctionExecutionException : Exception
{
    public string FunctionName { get; }

    public string? ErrorCode { get; }

    public ExecutionStatus Status { get; }

    public bool IsCancelled => Status == ExecutionStatus.Cancelled
        || string.Equals(ErrorCode, ExecutionErrorCodes.Cancelled, StringComparison.Ordinal);

    public FunctionExecutionException(
        string functionName,
        string message,
        string? errorCode = null,
        ExecutionStatus status = ExecutionStatus.Failed)
        : base(message)
    {
        FunctionName = functionName;
        ErrorCode = errorCode;
        Status = status;
    }

    public FunctionExecutionException(
        string functionName,
        string message,
        Exception innerException,
        string? errorCode = null,
        ExecutionStatus status = ExecutionStatus.Failed)
        : base(message, innerException)
    {
        FunctionName = functionName;
        ErrorCode = errorCode;
        Status = status;
    }
}

public class FunctionNotFoundException : Exception
{
    public string FunctionName { get; }

    public FunctionNotFoundException(string functionName)
        : base($"函数未找到: {functionName}")
    {
        FunctionName = functionName;
    }

    public FunctionNotFoundException(string functionName, string message)
        : base(message)
    {
        FunctionName = functionName;
    }

    public FunctionNotFoundException(string functionName, Exception innerException)
        : base($"函数未找到: {functionName}", innerException)
    {
        FunctionName = functionName;
    }
}

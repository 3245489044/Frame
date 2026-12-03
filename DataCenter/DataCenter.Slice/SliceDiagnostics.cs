using System.Diagnostics;

namespace DataCenter.Slice;

/// <summary>切面运行期诊断出口（捕获失败/钩子不可用必须可见，禁静默）。</summary>
public static class SliceDiagnostics
{
    /// <summary>结构化失败事件（宿主/测试可订阅；参数 = 码 + 异常）。</summary>
    public static event Action<string, Exception?>? Reported;

    public static void Report(string code, Exception? error)
    {
        Trace.TraceWarning($"[slice.{code}] {error?.GetType().Name}: {error?.Message}");
        Reported?.Invoke(code, error);
    }
}

/// <summary>因果来源端口：由宿主从 ambient 读取（内核不认识 run/round/iteration）。</summary>
public interface ISliceCauseSource
{
    string? CurrentCauseJson();
}

/// <summary>委托实现：宿主把 ambient（如 run 作用域事实）投影为不透明 JSON，内核与适配层都不认识其字段语义。</summary>
public sealed class DelegateSliceCauseSource : ISliceCauseSource
{
    private readonly Func<string?> _read;

    public DelegateSliceCauseSource(Func<string?> read)
        => _read = read ?? throw new ArgumentNullException(nameof(read));

    public string? CurrentCauseJson() => _read();
}

/// <summary>默认实现：无因果（空 cause 可被计数，SL7）。</summary>
public sealed class NullSliceCauseSource : ISliceCauseSource
{
    public static NullSliceCauseSource Instance { get; } = new();

    public string? CurrentCauseJson() => null;
}

namespace Modules.Threading.Orchestration;

/// <summary>
/// 轨迹汇聚口：Modules.Threading 不引日志库，由宿主注入实现（写日志/指标）。
/// </summary>
public interface IWorkTraceSink
{
    void Write(in WorkTraceEntry entry);
}

/// <summary>空汇聚口（未装配 / 压测时使用）。</summary>
public sealed class NullWorkTraceSink : IWorkTraceSink
{
    public static readonly NullWorkTraceSink Instance = new();

    private NullWorkTraceSink()
    {
    }

    public void Write(in WorkTraceEntry entry)
    {
    }
}

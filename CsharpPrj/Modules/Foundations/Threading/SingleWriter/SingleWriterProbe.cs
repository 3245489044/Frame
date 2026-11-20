using System.Collections.Concurrent;

namespace Modules.Threading;

/// <summary>
/// 单写 actor 的非泛型探针：让「写卡住」在取证面上可读（当前项 / 队列深度 / worker 存活）。
/// 通用层零业务依赖：只暴露状态快照，不引用任何 store / DB 类型。
/// </summary>
public interface ISingleWriterProbe
{
    /// <summary>actor 名（如 <c>sqlite-writer:agent.db</c>）。</summary>
    string Name { get; }

    /// <summary>worker 当前正在执行的工作项标签；无则 null。</summary>
    string? CurrentWork { get; }

    /// <summary>已入队未取出的工作项数。</summary>
    int QueueDepth { get; }

    /// <summary>worker 线程是否存活（false ⇒ 提交必被拒绝，不再静默排队）。</summary>
    bool IsWorkerAlive { get; }

    /// <summary>调用方等待上限。</summary>
    TimeSpan CallerWaitTimeout { get; }

    /// <summary>是否已停止/已退出。</summary>
    bool IsStopped { get; }
}

/// <summary>
/// 单写 actor 探针注册表（进程级只读快照面）：actor 构造即注册，取证瞬间读取。
/// 弱引用持有，避免取证面延长 actor 生命周期。
/// </summary>
public static class SingleWriterProbeRegistry
{
    private static readonly ConcurrentDictionary<string, WeakReference<ISingleWriterProbe>> Probes =
        new(StringComparer.Ordinal);

    /// <summary>注册（同名覆盖：写通道按库路径唯一，重复构造即替换旧探针）。</summary>
    public static void Register(ISingleWriterProbe probe)
    {
        ArgumentNullException.ThrowIfNull(probe);
        Probes[probe.Name] = new WeakReference<ISingleWriterProbe>(probe);
    }

    /// <summary>抓取全部 actor 的可序列化状态快照（取证用；已回收/异常项跳过，不抛）。</summary>
    public static IReadOnlyList<object> Snapshot()
    {
        var list = new List<object>();
        foreach (var kv in Probes)
        {
            if (!kv.Value.TryGetTarget(out var probe)) continue;
            try
            {
                list.Add(new
                {
                    name = probe.Name,
                    currentWork = probe.CurrentWork,
                    queueDepth = probe.QueueDepth,
                    workerAlive = probe.IsWorkerAlive,
                    stopped = probe.IsStopped,
                    waitTimeoutMs = (long)probe.CallerWaitTimeout.TotalMilliseconds,
                });
            }
            catch
            {
                list.Add(new { name = kv.Key, capture = "failed" });
            }
        }
        return list;
    }
}

/// <summary>
/// 卡死取证证据源：把「单写通道当前项/队列/存活」注入 <see cref="HangEvidenceAssembler"/>。
/// 解决「命令 hang 只报未返回、无法答卡在哪一项」的归因缺口。
/// </summary>
public sealed class SingleWriterEvidenceSource : IHangEvidenceSource
{
    /// <summary>进程级单份（无状态，可直接共享）。</summary>
    public static SingleWriterEvidenceSource Shared { get; } = new();

    public string Name => "single-writer";

    public object? Capture() => SingleWriterProbeRegistry.Snapshot();
}

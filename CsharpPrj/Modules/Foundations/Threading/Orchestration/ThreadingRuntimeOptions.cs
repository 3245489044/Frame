namespace Modules.Threading.Orchestration;

/// <summary>
/// 运行时配置（L3）：每个车道的并发/队列/丢弃策略与三种预算必须在结构事实中显式出现，
/// 禁止硬编码在调用点（LanePolicy 门禁读取本类型）。
/// </summary>
public sealed class ThreadingRuntimeOptions
{
    /// <summary>全局模式：Off=全 inline 回退；Shadow=只记账；Enforce=拒绝违规。</summary>
    public ThreadingRuntimeMode Mode { get; init; } = ThreadingRuntimeMode.Enforce;

    /// <summary>UI 车道单次工作上限（毫秒）：超预算即拒绝长工作。</summary>
    public int UiBudgetMs { get; init; } = 8;

    /// <summary>UI 交付唯一入口（宿主注入 WinForms 适配；null ⇒ 内联，便于无窗口自检）。</summary>
    public IThreadDispatcher? UiDispatcher { get; init; }

    /// <summary>UI 线程 id（观测用；默认取当前线程，宿主应在 UI 线程创建运行时时装配）。</summary>
    public int UiThreadId { get; init; } = ThreadContext.IsMainThread ? Environment.CurrentManagedThreadId : 0;

    public bool TraceEnabled { get; init; } = true;

    /// <summary>成功工作项的轨迹采样间隔（毫秒）；失败/超时始终记录。</summary>
    public int TraceSampleEveryMs { get; init; } = 5000;

    public IWorkTraceSink? TraceSink { get; init; }

    /// <summary>车道策略表（六个车道必须齐全，缺一即 <see cref="Validate"/> 抛）。</summary>
    public IReadOnlyDictionary<ThreadLane, LaneOptions> Lanes { get; init; }
        = new Dictionary<ThreadLane, LaneOptions>();

    /// <summary>默认策略（文档 §3.5 表；Background 并发 = max(1, min(4, CPU-1))）。</summary>
    public static ThreadingRuntimeOptions CreateDefault()
    {
        var background = Math.Max(1, Math.Min(4, Environment.ProcessorCount - 1));
        var lanes = new Dictionary<ThreadLane, LaneOptions>
        {
            [ThreadLane.Ui] = new(ThreadLane.Ui, 1, 1, WorkDropPolicy.RejectNewest),
            [ThreadLane.Refresh] = new(ThreadLane.Refresh, 1, 2, WorkDropPolicy.DropOldest),
            [ThreadLane.Compose] = new(ThreadLane.Compose, 1, 2, WorkDropPolicy.DropOldest),
            [ThreadLane.Layout] = new(ThreadLane.Layout, 1, 4, WorkDropPolicy.DropOldest),
            [ThreadLane.EngineIo] = new(ThreadLane.EngineIo, 2, 8, WorkDropPolicy.RejectNewest),
            [ThreadLane.Background] = new(ThreadLane.Background, background, 16, WorkDropPolicy.DropOldest)
        };

        return new ThreadingRuntimeOptions { Lanes = lanes };
    }

    /// <summary>取车道策略；未声明即抛（禁静默取默认，避免「漏声明 = 无界」）。</summary>
    public LaneOptions Lane(ThreadLane lane)
    {
        if (!Lanes.TryGetValue(lane, out var options))
            throw new InvalidOperationException($"车道 {lane} 未声明并发/队列策略（INV-2：禁止无界）。");
        return options;
    }

    /// <summary>结构校验：六车道齐全、并发/容量 &gt; 0、预算与采样合法。</summary>
    public ThreadingRuntimeOptions Validate()
    {
        foreach (var lane in Enum.GetValues<ThreadLane>())
        {
            if (!Lanes.TryGetValue(lane, out var options))
                throw new InvalidOperationException($"车道 {lane} 未声明并发/队列策略（INV-2：禁止无界）。");

            if (options.MaxConcurrency <= 0)
                throw new ArgumentOutOfRangeException(nameof(Lanes), $"车道 {lane} 的 MaxConcurrency 必须 > 0。");

            if (options.QueueCapacity <= 0)
                throw new ArgumentOutOfRangeException(nameof(Lanes), $"车道 {lane} 的 QueueCapacity 必须 > 0。");
        }

        if (UiBudgetMs <= 0)
            throw new ArgumentOutOfRangeException(nameof(UiBudgetMs), "UiBudgetMs 必须 > 0。");

        if (TraceSampleEveryMs < 0)
            throw new ArgumentOutOfRangeException(nameof(TraceSampleEveryMs), "TraceSampleEveryMs 不得为负。");

        return this;
    }
}

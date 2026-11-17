namespace WorkflowExecution.Pipeline;

/// <summary>管线上下文键（框架侧单点）：装配方经此挂观测器，不新增域依赖。</summary>
public static class PipelineContextKeys
{
    /// <summary>可选观测器（<see cref="IPipelineObserver"/>）；缺省 ⇔ 零行为变化。</summary>
    public const string Observer = "pipeline.observer";
}

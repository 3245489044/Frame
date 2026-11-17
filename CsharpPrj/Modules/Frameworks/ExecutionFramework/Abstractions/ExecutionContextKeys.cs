namespace ExecutionFramework.Abstractions;

/// <summary>执行框架上下文键（单点）：装配方经此挂观测器，不新增域依赖。</summary>
public static class ExecutionContextKeys
{
    /// <summary>可选实体观测器（<see cref="IEntityExecutionObserver"/>）；缺省 ⇔ 零行为变化。</summary>
    public const string EntityObserver = "entity.observer";
}
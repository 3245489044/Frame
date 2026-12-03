namespace Modules.Threading.Orchestration;

/// <summary>
/// 单车道策略声明（结构事实，INV-2：<c>MaxConcurrency</c>/<c>QueueCapacity</c> 必须显式 &gt; 0，禁止无界）。
/// <para><see cref="Mode"/> 为 null 表示继承 <see cref="ThreadingRuntimeOptions.Mode"/>；
/// 置 <see cref="ThreadingRuntimeMode.Off"/> 即该车道单独 inline 回退。</para>
/// </summary>
public sealed record LaneOptions(
    ThreadLane Lane,
    int MaxConcurrency,
    int QueueCapacity,
    WorkDropPolicy DropPolicy,
    ThreadingRuntimeMode? Mode = null,
    bool RequireTypedKey = false);

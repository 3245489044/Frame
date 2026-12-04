
#nullable enable
using System.Threading;
using FrameworkAbstractions.WinFormsAbstractions;
using Share.EventBindingOrchestrator.Abstractions;
using Share.EventBindingOrchestrator.Invocation;

namespace Share.EventBindingOrchestrator.Execution;

public enum FunctionCallSource
{
    ButtonClick,
    InitCommand,
    ExecCommand,
    CommandExecutor,
    ExternalPort,
    MatrixSink,
    Other
}

/// <summary>
/// 函数渲染副作用元数据（阶段2.2：替代 FunctionExecutedRenderBridge 的 StartsWith("LoadConfig") 前缀黑魔法）。
/// 由执行门面（FunctionCallFacade）解析并随 FunctionExecuted 事件携带；消费方（渲染桥）据此裁决是否重渲染。
/// </summary>
public enum RenderingAffinity
{
    /// <summary>函数执行不触发 UI 渲染（默认）。</summary>
    None,

    /// <summary>函数内部已完成完整渲染（如 LoadConfig 类 → LoadAndRender），渲染桥不得再次重渲染。</summary>
    SelfRendered,

    /// <summary>函数执行后需重放作用域快照（如填充列表类）。</summary>
    ReRenderScope
}

public enum ExecutionMode
{
    Auto,
    Background,
    FireAndForget,
    Sync
}

public sealed record FunctionCallRequest
{
    public required string FunctionName { get; init; }

    public Dictionary<string, object?>? Parameters { get; init; }

    public FunctionCallSource Source { get; init; } = FunctionCallSource.Other;

    public ExecutionMode Mode { get; init; } = ExecutionMode.Auto;

    public int TimeoutMs { get; init; } = InteractionDefaults.DefaultFunctionTimeoutMs;

    public DateTime Timestamp { get; init; } = DateTime.UtcNow;

    /// <summary>调用关联 ID（opId）：由发起方创建并贯穿全链，用于归因与观测。</summary>
    public Guid? CorrelationId { get; init; }

    /// <summary>函数渲染副作用元数据（可空：null = 由执行门面按函数名推断，见 FunctionCallFacade.ResolveRenderingAffinity）。</summary>
    public RenderingAffinity? RenderingAffinity { get; init; }

    /// <summary>输出目标（可选）：随请求透传内核，供输出落地/落地计划使用（EcsEventBus 单入口所需）。</summary>
    public string? OutputTarget { get; init; }

    /// <summary>调用方取消令牌（可选）：命令层等待超时可提前终止在途调用（双时钟对齐）。</summary>
    public CancellationToken? CallerToken { get; init; }
}

/// <summary>
/// 统一函数调用门面（下沉自 BackEndDriven.Gate，单一实现权威——[CR: axioms:Strategy.SingleImplementation@consume]）。
/// 已收敛为 <see cref="InvocationKernel"/> 的外观：执行 + 生命周期 + 分类 + 观测统一由内核承载，
/// 本门面仅做请求翻译与 <see cref="FunctionCallFacadeResult"/>（外部契约见 IEventPlatform）投影。
/// </summary>
public static class FunctionCallFacade
{
    public static async Task<FunctionCallFacadeResult> ExecuteAsync(FunctionCallRequest request)
    {
        PortGuard.Required(request, nameof(request));

        // 阶段2.2：渲染副作用元数据解析（显式声明优先，否则按函数名推断）——随结果携带，供事件/渲染桥消费。
        var affinity = ResolveRenderingAffinity(request);

        var invocation = new InvocationRequest(
            request.FunctionName,
            request.Parameters ?? new Dictionary<string, object?>(),
            ToSource(request.Source),
            // 单一权威计时：预算=请求超时（<=0 不设绝对上限）；空闲窗口关闭（默认）——慢函数不再被全局空闲看门狗误杀。
            new InvocationBudget(AbsoluteMs: request.TimeoutMs > 0 ? request.TimeoutMs : null, IdleMs: null),
            OutputTarget: request.OutputTarget,
            CorrelationId: request.CorrelationId,
            CallerToken: request.CallerToken);

        var result = await InvocationKernel.ExecuteAsync(invocation).ConfigureAwait(false);

        return new FunctionCallFacadeResult(
            result.IsSuccess,
            result.IsSuccess ? result.Output?.ToString() : null,
            result.IsSuccess ? null : (result.Error ?? "未知错误"),
            result.ElapsedMs,
            affinity,
            // E4：归因分类与原始输出不再在门面边界丢失（框架错/函数错可区分，落地计划不退化文本）。
            result.Outcome,
            result.Output,
            result.OpId)
        {
            ErrorCode = result.ErrorCode
        };
    }

    public static FunctionCallFacadeResult ExecuteSyncRequest(FunctionCallRequest request)
    {
        PortGuard.Required(request, nameof(request));

        // E1：预算透传（原写死 -1 ⇒ 调用方以为有预算、实际无上限）。
        return RunSyncCore(() => ExecuteAsync(request), request.TimeoutMs);
    }

    /// <summary>
    /// 来源映射（单一枚举收敛）：函数调用来源唯一词表为 <see cref="InvocationSource"/>；
    /// 外部枚举仅作词表入口，逐值映射并穷举（未知值显式失败，禁静默 Unknown）。
    /// </summary>
    private static InvocationSource ToSource(FunctionCallSource source) => source switch
    {
        FunctionCallSource.ButtonClick => InvocationSource.ButtonClick,
        FunctionCallSource.ExecCommand => InvocationSource.ExecCommand,
        FunctionCallSource.CommandExecutor => InvocationSource.CommandClick,
        FunctionCallSource.InitCommand => InvocationSource.InitCommand,
        FunctionCallSource.MatrixSink => InvocationSource.MatrixSink,
        FunctionCallSource.ExternalPort => InvocationSource.ExternalPort,
        FunctionCallSource.Other => InvocationSource.Unknown,
        _ => throw new ArgumentOutOfRangeException(nameof(source), source,
            "未映射的函数调用来源（新增枚举值须同步映射，禁静默归入 Unknown）")
    };

    /// <summary>
    /// 渲染副作用元数据解析（M5·注册化降级路径，方案 §六 风险表）：显式声明优先；
    /// 否则按显式映射表（函数名 → RenderingAffinity，覆盖 UIToolbox 已注册的加载渲染类函数）解析；兜底 None。
    /// 删除前缀推断（StartsWith("LoadConfig") 语义编码在命名约定；改名/新增函数即破坏抑制行为）。
    /// TODO：迁移至函数注册表元数据（ITrConfigRegistry 扩展 RenderingAffinity，UIToolbox 注册时显式声明）后删除映射表。
    /// </summary>
    private static readonly IReadOnlyDictionary<string, RenderingAffinity> AffinityOverrides =
        new Dictionary<string, RenderingAffinity>(StringComparer.OrdinalIgnoreCase)
        {
            ["LoadConfig"] = RenderingAffinity.SelfRendered,
            ["LoadConfigToTarget"] = RenderingAffinity.SelfRendered,
            ["LoadSidePanel"] = RenderingAffinity.SelfRendered,
            ["BrowseConfigFile"] = RenderingAffinity.SelfRendered,
            ["LoadJsonConfigList"] = RenderingAffinity.ReRenderScope,
            // 表面/面板用户态写入：改的是渲染输入（主题键、面板状态），执行后必须重放快照，
            // 否则「已保存但不重绘」——2026-11-12 像素恒不变失败链的直接成因。
            ["Ui_SurfaceParamSave"] = RenderingAffinity.ReRenderScope,
            ["Ui_PanelStateReset"] = RenderingAffinity.ReRenderScope,
            // 面板用户态保存：与 Ui_SurfaceParamSave / Ui_PanelStateReset 同一个布局用户态存储
            //（SurfaceQualitySettings 的 panels 兜底读源 = 渲染输入），原漏登记 ⇒ 非空 scope 下靠隐式重绘掩盖；
            // 判定点前移后必须显式补登，与「Reset 已登记、Save 未登记」的不对称收口。
            ["Ui_PanelStateSave"] = RenderingAffinity.ReRenderScope,
        };

    private static RenderingAffinity ResolveRenderingAffinity(FunctionCallRequest request)
    {
        if (request.RenderingAffinity is { } explicitAffinity)
            return explicitAffinity;

        return AffinityOverrides.TryGetValue(request.FunctionName, out var affinity)
            ? affinity
            : RenderingAffinity.None;
    }

    /// <summary>同步等待辅助（下沉自 BackEndDriven.Utilities.AsyncHelper——Share 层不依赖 Operation 层）。
    /// R5：不再用 Task.Run 包裹 async 方法（消除线程池嵌套）；预算到期经 Task.Wait 判定，超时抛出可归因异常。</summary>
    private static TResult RunSyncCore<TResult>(Func<Task<TResult>> asyncFunc, int timeoutMilliseconds)
    {
        asyncFunc = PortGuard.Required(asyncFunc, nameof(asyncFunc));

        var task = asyncFunc();
        if (timeoutMilliseconds > 0)
        {
            if (!task.Wait(timeoutMilliseconds))
            {
                throw new TimeoutException(
                    $"异步任务未在 {timeoutMilliseconds}ms 内完成，可能已死锁或挂起。");
            }
        }

        return task.GetAwaiter().GetResult();
    }
}

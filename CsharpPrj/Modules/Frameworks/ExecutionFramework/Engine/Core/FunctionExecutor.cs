using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using ExecutionFramework.Abstractions;
using TConfig;

namespace ExecutionFramework.Engine;

public class FunctionExecutor : TConfig.IFunctionExecutor
{
    /// <summary>诊断探针钩子（宿主注入日志器）；用于定位函数委托是否真正启动/完成。缺省 no-op。</summary>
    public static Action<string, object?>? Trace { get; set; }

    /// <summary>
    /// 插件函数回退（A-4 接线）：由插件宿主在装配期注入，签名收窄为 <c>name → Delegate?</c>，
    /// 使执行框架**不依赖**插件契约类型。缺省 null = 未启用（行为与历史一致）。
    /// <para>解析顺序按契约：<b>插件表 → 全局注册表</b>（bare 名）；歧义由注入方拒绝（返回 null）。</para>
    /// </summary>
    public static Func<string, Delegate?>? PluginFunctionFallback { get; set; }

    private readonly ITrConfigRegistry _registry;
    private readonly IParameterProcessor _parameterProcessor;
    private readonly ITypeConverter _typeConverter;
    private readonly TimeSpan _defaultTimeout;

    public FunctionExecutor(
        ITrConfigRegistry registry,
        IParameterProcessor parameterProcessor,
        ITypeConverter typeConverter,
        TimeSpan? defaultTimeout = null)
    {
        _registry = registry ?? throw new ArgumentNullException(nameof(registry));
        _parameterProcessor = parameterProcessor ?? throw new ArgumentNullException(nameof(parameterProcessor));
        _typeConverter = typeConverter ?? throw new ArgumentNullException(nameof(typeConverter));
        _defaultTimeout = defaultTimeout ?? TimeSpan.FromSeconds(30);
    }


    public async Task<ExecutionResult> ExecuteAsync(string functionName, object?[]? parameters, IExecutionContext? context = null)
    {
        // A-4：bare 名先解插件表（扩展域自产、可原子换代），未命中再落全局注册表（宿主域）。
        var pluginHandler = PluginFunctionFallback?.Invoke(functionName);
        if (pluginHandler is not null)
            return await ExecuteAsync(pluginHandler, parameters, context);

        if (!_registry.TryGetConfig(functionName, out var config))
            return ExecutionResult.Failure($"Function '{functionName}' not found in registry");

        var execContext = EnsureExecutionContext(context);

        return await ExecuteAsync(config, parameters, execContext);
    }

    public async Task<ExecutionResult> ExecuteAsync(string functionName, Dictionary<string, object> namedParameters, IExecutionContext? context = null)
    {
        // A-4：与位置参数重载同一解析顺序（插件表 → 全局注册表），不得两条路径口径不同。
        var pluginHandler = PluginFunctionFallback?.Invoke(functionName);
        if (pluginHandler is not null)
            return await ExecuteAsync(pluginHandler, namedParameters, context);

        if (!_registry.TryGetConfig(functionName, out var config))
            return ExecutionResult.Failure($"Function '{functionName}' not found in registry");

        var execContext = EnsureExecutionContext(context);
        return await ExecuteWithTimeoutAsync(
            async (args, ct) =>
            {
                var args2 = ParameterTransformer.ForConfig(config, _typeConverter).Transform(args);
                return await InvokeDelegateAsync(config, args2, ct);
            },
            namedParameters, execContext);
    }

    public async Task<ExecutionResult> ExecuteAsync(Delegate function, object? parameters, IExecutionContext? context = null)
    {
        if (function == null) return ExecutionResult.Failure("Function delegate is null");

        var execContext = EnsureExecutionContext(context);
        return await ExecuteWithTimeoutAsync(
            async (args, ct) =>
            {
                var method = function.Method;
                var args2 = ParameterTransformer.ForMethod(method, _typeConverter).Transform(args);
                return await InvokeDelegateAsync(function, args2, ct);
            },
            parameters, execContext);
    }

    public async Task<ExecutionResult> ExecuteAsync(TConfig.IFunctionUnit unit, object? input, IExecutionContext? context = null)
    {
        if (unit == null) return ExecutionResult.Failure("Function unit is null");
        var execContext = EnsureExecutionContext(context);
        return await unit.ExecuteAsync(input, execContext);
    }

    public async Task<ExecutionResult> ExecuteAsync(ITrConfig config, object?[]? parameters, IExecutionContext? context = null)
    {
        if (config == null) return ExecutionResult.Failure("TrConfig is null");

        var execContext = EnsureExecutionContext(context);
        return await ExecuteWithTimeoutAsync(
            async (args, ct) =>
            {
                var args2 = ParameterTransformer.ForConfig(config, _typeConverter).Transform(args);
                return await InvokeDelegateAsync(config, args2, ct);
            },
            parameters, execContext);
    }

    public async Task<ExecutionResult<TResult>> ExecuteAsync<TResult>(string functionName, object?[]? parameters, IExecutionContext? context = null)
    {
        var result = await ExecuteAsync(functionName, parameters, context);
        return ExecutionResult<TResult>.From(result);
    }



    public async Task<FunctionExecutionResult> ExecuteFunctionAsync(
        string functionName, Dictionary<string, object?> parameters)
    {
        var dictParams = parameters?.ToNonNullDictionary()
            ?? new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);

        var result = await ExecuteAsync(functionName, dictParams);
        return new FunctionExecutionResult
        {
            IsSuccess = result.IsSuccess,
            Value = result.Value,
            ErrorMessage = result.ErrorMessage,
            ErrorCode = result.ErrorCode,
            IsCancelled = result.IsCancelled,
            ExecutionTime = result.ExecutionTime
        };
    }

    public bool HasFunction(string functionName)
    {
        return _registry.TryGetConfig(functionName, out _);
    }

    public IEnumerable<string> GetFunctionNames()
    {
        return _registry.GetRegisteredNames();
    }


    private static TConfig.ExecutionContext EnsureExecutionContext(IExecutionContext? context)
    {
        if (context is TConfig.ExecutionContext execContext)
            return execContext;

        var result = new TConfig.ExecutionContext();

        if (context != null)
        {
            result.CancellationToken = context.CancellationToken;
            result.ServiceProvider = context.ServiceProvider;
            result.WorkflowId = context.WorkflowId;
            result.NodeKey = context.NodeKey;
            foreach (var kvp in context.Items)
                result.Items[kvp.Key] = kvp.Value;
        }
        return result;
    }

    private async Task<ExecutionResult> ExecuteWithTimeoutAsync(
        Func<object?, CancellationToken, Task<object?>> executeFunc,
        object? parameters,
        TConfig.ExecutionContext context)

    {
        var stopwatch = Stopwatch.StartNew();
        CancellationTokenSource? cts = null;
        try
        {
            var processedParams = parameters != null
                ? await _parameterProcessor.ProcessAsync(parameters, _registry, context)
                : null;

            cts = CancellationTokenSource.CreateLinkedTokenSource(context.CancellationToken);
            // 单一权威计时（P2）：框架已提供 ct（内核 AEF 预算已承载超时）→ 不再叠加内层 _defaultTimeout，
            // 避免 60s 预算的 plan 被内层 30s 误杀；仅对无外部预算的直接调用保留安全兜底。
            if (context.CancellationToken == CancellationToken.None)
                cts.CancelAfter(_defaultTimeout);

            var result = await executeFunc(processedParams, cts.Token);
            stopwatch.Stop();

            if (result is bool boolResult)
            {
                return boolResult
                    ? ExecutionResult.Succeed(result, stopwatch.Elapsed)
                    : ExecutionResult.Fail("注册函数返回 false（失败，详情经 FsLog 记录）");
            }

            return ExecutionResult.Succeed(result, stopwatch.Elapsed);
        }
        catch (OperationCanceledException) when (cts is { IsCancellationRequested: true }
            && !context.CancellationToken.IsCancellationRequested)
        {
            stopwatch.Stop();
            return ExecutionResult.Timeout();
        }
        catch (OperationCanceledException)
        {
            stopwatch.Stop();
            return ExecutionResult.Cancelled();
        }
        catch (TimeoutException)
        {
            stopwatch.Stop();
            return ExecutionResult.Timeout();
        }
        catch (Exception ex)
        {
            stopwatch.Stop();
            var special = ClassifyWrappedControlFlow(ex, cts, context.CancellationToken, stopwatch.Elapsed);
            if (special != null) return special;

            // 展开 TargetInvocationException 内层：只回传 ex.Message 会把真实类型/栈吞成
            // "Exception has been thrown by the target of an invocation."。
            return ExecutionResult.Failure(ExceptionText.Describe(ex), ex);
        }
        finally
        {
            cts?.Dispose();
        }
    }

    /// <summary>
    /// 通用委托执行入口（框架层统一 数组委托适配 / 异步解包 / 超时 / 取消 / 异常→ExecutionResult）。
    /// 区分两类委托：
    ///  ① 数组委托 —— 唯一参数为 object[]（如 AutoRegister passthrough 反射注册的 Func&lt;object[], Task&lt;object&gt;&gt;）：
    ///     把参数数组作为单个 object[] 传入（DynamicInvoke(new object[] { args })）。
    ///  ② 位置参数委托 —— 如 MathLibrary 的 Func&lt;double,double,double&gt;：逐位展开（DynamicInvoke(args)）。
    /// 消费方：FunctionTesterFunctions.Func_Execute 等直接持有委托的执行点，复用本框架完整异常处理，
    /// 避免各点自行 DynamicInvoke + 吞异常导致失败被静默。
    /// </summary>
    public async Task<ExecutionResult> ExecuteDelegateAsync(Delegate function, object?[]? args, CancellationToken cancellationToken = default)
    {
        if (function == null)
            return ExecutionResult.Failure("委托为空");

        var stopwatch = Stopwatch.StartNew();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        // Fix·单一时钟（R1/E3）：与 ExecuteWithTimeoutAsync 对齐——已有外部 ct（框架 AEF 预算承载超时）时不叠加内层 30s，
        // 避免长任务被内层默认超时误杀；仅对无外部预算的直接调用保留安全兜底。
        if (cancellationToken == CancellationToken.None)
            cts.CancelAfter(_defaultTimeout);

        try
        {
            var parms = function.Method.GetParameters();
            var isArrayDelegate = parms.Length == 1 && parms[0].ParameterType == typeof(object[]);

            var invokeArgs = isArrayDelegate
                ? new object?[] { args! }
                : CancellationTokenInjector.Inject(function, args!, cts.Token);

            var result = await TConfig.TaskHelper.InvokeAndUnwrapAsync(
                () => function.DynamicInvoke(invokeArgs),
                function.Method.ReturnType,
                cts.Token).ConfigureAwait(false);

            stopwatch.Stop();
            return ExecutionResult.Succeed(result, stopwatch.Elapsed);
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            stopwatch.Stop();
            return ExecutionResult.Timeout();
        }
        catch (OperationCanceledException)
        {
            stopwatch.Stop();
            return ExecutionResult.Cancelled();
        }
        catch (TimeoutException)
        {
            stopwatch.Stop();
            Trace?.Invoke("FunctionExecutor_DelegateFailed",
                new { method = function.Method?.Name, error = "委托执行超时", elapsedMs = stopwatch.ElapsedMilliseconds });
            return ExecutionResult.Timeout();
        }
        catch (TargetInvocationException ex)
        {
            stopwatch.Stop();
            var inner = ex.InnerException ?? ex;
            var special = ClassifyWrappedControlFlow(ex, cts, cancellationToken, stopwatch.Elapsed);
            if (special != null) return special;

            Trace?.Invoke("FunctionExecutor_DelegateFailed",
                new { method = function.Method?.Name, error = inner.Message, errorType = inner.GetType().Name, elapsedMs = stopwatch.ElapsedMilliseconds });
            return ExecutionResult.Failure(ExceptionText.Describe(inner), inner);
        }
        catch (Exception ex)
        {
            stopwatch.Stop();
            var special = ClassifyWrappedControlFlow(ex, cts, cancellationToken, stopwatch.Elapsed);
            if (special != null) return special;

            Trace?.Invoke("FunctionExecutor_DelegateFailed",
                new { method = function.Method?.Name, error = ex.Message, errorType = ex.GetType().Name, elapsedMs = stopwatch.ElapsedMilliseconds });
            return ExecutionResult.Failure(ExceptionText.Describe(ex), ex);
        }
    }

    private static ExecutionResult? ClassifyWrappedControlFlow(
        Exception exception,
        CancellationTokenSource? cts,
        CancellationToken externalToken,
        TimeSpan elapsed)
    {
        var controlled = FindControlledException(exception);
        if (controlled != null)
            return ControlledFailure(controlled, exception, elapsed);

        var hasTimeout = HasInner<TimeoutException>(exception);
        var hasCancellation = HasInner<OperationCanceledException>(exception);
        if (hasTimeout || (hasCancellation && cts is { IsCancellationRequested: true } && !externalToken.IsCancellationRequested))
            return ExecutionResult.Timeout();
        if (hasCancellation || externalToken.IsCancellationRequested)
            return ExecutionResult.Cancelled();

        return null;
    }

    private static bool HasInner<T>(Exception? exception) where T : Exception
    {
        for (var current = exception; current != null; current = current.InnerException)
        {
            if (current is T) return true;
        }
        return false;
    }

    private static FunctionExecutionException? FindControlledException(Exception? exception)
    {
        // 反射/异步适配可能包一层或多层 TargetInvocationException；只按异常类型恢复受控终态，
        // 绝不匹配错误文案，也不把任意 OperationCanceledException 误标为用户取消。
        for (var current = exception; current != null; current = current.InnerException)
        {
            if (current is FunctionExecutionException controlled)
                return controlled;
        }

        return null;
    }

    private static ExecutionResult ControlledFailure(
        FunctionExecutionException controlled,
        Exception original,
        TimeSpan elapsed)
        => new()
        {
            IsSuccess = false,
            ErrorMessage = controlled.Message,
            ErrorCode = controlled.ErrorCode
                ?? (controlled.IsCancelled ? ExecutionErrorCodes.Cancelled : ExecutionErrorCodes.ExecutionFailed),
            Status = controlled.IsCancelled ? ExecutionStatus.Cancelled : controlled.Status,
            Exception = original,
            ExecutionTime = elapsed
        };

    private static async Task<object?> InvokeDelegateAsync(Delegate function, object[] args, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var invokeArgs = CancellationTokenInjector.Inject(function, args, cancellationToken);
        return await TConfig.TaskHelper.InvokeAndUnwrapAsync(
            () => function.DynamicInvoke(invokeArgs),
            function.Method.ReturnType,
            cancellationToken);
    }

    private static async Task<object?> InvokeDelegateAsync(ITrConfig config, object[] args, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        // 取消贯穿（P3）：FunctionDescriptor 携带底层 Delegate；若其声明了 CancellationToken 参数，
        // 则把调用方 ct 注入到正确位置，使框架取消能贯穿到真正执行子进程的函数（如 ClineClient）。
        // config.Parameters 已过滤 ct（见 FunctionDescriptor.FromDelegate），故这里在 args 上补位。
        var invokeArgs = config is TConfig.FunctionDescriptor fd && fd.Delegate != null
            ? CancellationTokenInjector.Inject(fd.Delegate, args, cancellationToken)
            : args;
        return await TConfig.TaskHelper.InvokeAndUnwrapAsync(
            () => config.Invoke(invokeArgs),
            config.ReturnType,
            cancellationToken);
    }
}

/// <summary>
/// 异常文本展开：反射委托（<c>Delegate.DynamicInvoke</c>）抛出的 <see cref="TargetInvocationException"/>
/// 与类型构造器抛出的 <see cref="TypeInitializationException"/> 都会把真实异常藏在内层；只回传
/// <c>ex.Message</c> 时，前者只剩“Exception has been thrown by the target of an invocation.”，
/// 后者只剩“The type initializer for '…' threw an exception.”，类型与栈全部丢失。
/// 这里展开到最内层真实异常，并保留外层类型（两类外层的修复路径不同，不能丢）与最内层原始栈。
/// </summary>
internal static class ExceptionText
{
    public static string Describe(Exception ex)
    {
        var current = ex;
        while (current.InnerException is { } inner
               && current is TargetInvocationException or TypeInitializationException)
            current = inner;

        var stack = current.StackTrace;
        var text = string.IsNullOrEmpty(stack)
            ? $"{current.GetType().Name}: {current.Message}"
            : $"{current.GetType().Name}: {current.Message}{System.Environment.NewLine}{stack}";

        return ReferenceEquals(current, ex) ? text : $"{ex.GetType().Name} → {text}";
    }
}

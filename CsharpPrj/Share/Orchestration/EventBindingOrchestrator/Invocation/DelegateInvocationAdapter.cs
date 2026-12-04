#nullable enable

using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using FrameworkAbstractions.ComponentRegistry;
using TConfig;

namespace Share.EventBindingOrchestrator.Invocation;

/// <summary>
/// 默认适配器：经 IEventExecutionService（FunctionHub → 工作流/RGE → 注册委托）执行函数。
/// 保留既有执行路径的能力，但统一纳入内核生命周期/分类/观测，并取消贯穿到执行服务。
/// </summary>
public sealed class DelegateInvocationAdapter : IInvocationAdapter
{
    public bool SupportsCancellation => true;

    public async Task<object?> InvokeAsync(InvocationRequest request, IInvocationContext ctx)
    {
        var svc = AppServiceProvider.Resolve<IEventExecutionService>();
        if (svc == null)
            throw new InvocationFaultException(
                InvocationOutcome.FrameworkFault,
                "IEventExecutionService 未注册到 AppServiceProvider");

        var parameters = new Dictionary<string, object?>(request.Parameters);
        TConfig.ExecutionResult? result;
        try
        {
            result = await svc.ExecuteFunctionAsync(request.FunctionName, parameters, ctx.CancellationToken)
                .ConfigureAwait(false);
        }
        catch (FunctionExecutionException ex)
        {
            throw new InvocationFaultException(
                ex.IsCancelled ? InvocationOutcome.Cancelled : InvocationOutcome.FunctionFault,
                ex.Message,
                ex)
            {
                ErrorCode = ex.ErrorCode
            };
        }
        catch (FunctionNotFoundException ex)
        {
            throw new InvocationFaultException(InvocationOutcome.FunctionFault, ex.Message, ex)
            {
                ErrorCode = ExecutionErrorCodes.FunctionNotFound
            };
        }

        // 执行服务返回失败：抛结构化失败，由内核直接采信；取消与普通函数失败不得混同。
        if (result != null && !result.IsSuccess)
        {
            var executionException = result.Exception as FunctionExecutionException;
            var cancelled = result.IsCancelled || executionException?.IsCancelled == true;
            var errorCode = result.ErrorCode
                ?? executionException?.ErrorCode
                ?? (result.Exception is FunctionNotFoundException
                    ? ExecutionErrorCodes.FunctionNotFound
                    : null);
            throw new InvocationFaultException(
                cancelled ? InvocationOutcome.Cancelled : InvocationOutcome.FunctionFault,
                string.IsNullOrWhiteSpace(result.ErrorMessage)
                    ? $"函数 '{request.FunctionName}' 执行失败"
                    : result.ErrorMessage,
                result.Exception)
            {
                ErrorCode = errorCode
            };
        }

        return result?.Value;
    }
}

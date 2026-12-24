#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Modules.Frameworks.Tasks;

public sealed class TaskPreflightContext
{
    public TaskPreflightContext(
        TaskRequest request,
        TaskKindDescriptor kind,
        string taskId,
        TaskIdentity identity,
        TaskBudget budget,
        object? hostContext = null)
    {
        Request = request;
        Kind = kind;
        TaskId = taskId;
        Identity = identity;
        Budget = budget;
        HostContext = hostContext;
    }

    public TaskRequest Request { get; }
    public TaskKindDescriptor Kind { get; }
    public string TaskId { get; }
    public TaskIdentity Identity { get; }
    public TaskBudget Budget { get; }
    public object? HostContext { get; }
}

public interface ITaskPreflightContributor
{
    string Name { get; }
    int Order => 0;

    bool AppliesTo(TaskKindDescriptor kind) => true;

    ValueTask<TaskPreflightResult> CheckAsync(TaskPreflightContext context, CancellationToken cancellationToken);
}

public interface ITaskBudgetPlanner
{
    ValueTask<TaskBudgetPlan> PlanAsync(TaskPreflightContext context, CancellationToken cancellationToken);
}

public sealed class DefaultTaskBudgetPlanner : ITaskBudgetPlanner
{
    public static DefaultTaskBudgetPlanner Instance { get; } = new();

    public ValueTask<TaskBudgetPlan> PlanAsync(TaskPreflightContext context, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var limit = context.Budget.MaxInputChars;
        var estimated = 0;
        if (context.Request.Input is { ValueKind: not JsonValueKind.Undefined } input)
            estimated = input.GetRawText().Length;
        var within = !limit.HasValue || limit.Value <= 0 || estimated <= limit.Value;
        return ValueTask.FromResult(new TaskBudgetPlan
        {
            WithinBudget = within,
            EstimatedInputChars = estimated,
            MaxInputChars = limit,
        });
    }
}

public sealed class PreflightPipeline
{
    private readonly IReadOnlyList<ITaskPreflightContributor> _contributors;
    private readonly ITaskBudgetPlanner? _budgetPlanner;

    public PreflightPipeline(
        IEnumerable<ITaskPreflightContributor>? contributors = null,
        ITaskBudgetPlanner? budgetPlanner = null)
    {
        _contributors = (contributors ?? Array.Empty<ITaskPreflightContributor>())
            .Where(static c => c is not null)
            .OrderBy(static c => c.Order)
            .ToArray();
        _budgetPlanner = budgetPlanner;
    }

    public async ValueTask<TaskPreflightResult> RunAsync(TaskPreflightContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var checks = new List<TaskCheck>();
        var ready = true;
        var plan = default(TaskBudgetPlan);
        string? next = null;
        JsonElement? detail = null;

        foreach (var contributor in _contributors)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!contributor.AppliesTo(context.Kind))
                continue;

            TaskPreflightResult result;
            try
            {
                result = await contributor.CheckAsync(context, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                checks.Add(new TaskCheck
                {
                    Name = contributor.Name,
                    Ok = false,
                    Code = TaskErrorCodes.PreflightFailed,
                    Message = ex.Message,
                });
                ready = false;
                next ??= "修复预检异常后重试：" + contributor.Name;
                continue;
            }

            checks.AddRange(result.Checks);
            if (!result.Ready || result.Checks.Any(static c => !c.Ok))
                ready = false;
            if (result.Plan is not null)
                plan = result.Plan;
            if (!string.IsNullOrWhiteSpace(result.Next))
                next ??= result.Next;
            if (result.Detail.HasValue)
                detail ??= result.Detail;
        }

        if (_budgetPlanner is not null)
        {
            TaskBudgetPlan budgetPlan;
            try
            {
                budgetPlan = await _budgetPlanner.PlanAsync(context, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                checks.Add(new TaskCheck
                {
                    Name = "budget",
                    Ok = false,
                    Code = TaskErrorCodes.BudgetExceeded,
                    Message = ex.Message,
                });
                ready = false;
                next ??= "修复预算规划异常后重试";
                budgetPlan = new TaskBudgetPlan { WithinBudget = false };
            }

            plan ??= budgetPlan;
            if (!budgetPlan.WithinBudget)
            {
                ready = false;
                checks.Add(new TaskCheck
                {
                    Name = "budget",
                    Ok = false,
                    Code = TaskErrorCodes.BudgetExceeded,
                    Message = $"输入容量超预算：estimated={budgetPlan.EstimatedInputChars}, max={budgetPlan.MaxInputChars?.ToString() ?? "n/a"}",
                });
                next ??= "按 plan.suggestedDrops / plan.suggestedBatches 裁剪或分批后重试";
            }
            else if (!checks.Any(static c => string.Equals(c.Name, "budget", StringComparison.OrdinalIgnoreCase)))
            {
                checks.Add(new TaskCheck
                {
                    Name = "budget",
                    Ok = true,
                    Message = $"estimatedInputChars={budgetPlan.EstimatedInputChars}",
                });
            }
        }

        return new TaskPreflightResult
        {
            Ready = ready && checks.All(static c => c.Ok),
            Checks = checks,
            Plan = plan,
            Next = next,
            Detail = detail,
        };
    }
}

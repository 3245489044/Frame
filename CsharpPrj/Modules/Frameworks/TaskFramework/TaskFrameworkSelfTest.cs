#nullable enable

using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Modules.Frameworks.Tasks;

public sealed record TaskFrameworkSelfTestResult(string Name, bool Ok, string? Error = null);

public static class TaskFrameworkSelfTest
{
    public static async ValueTask<IReadOnlyList<TaskFrameworkSelfTestResult>> RunAsync(
        CancellationToken cancellationToken = default)
    {
        var results = new List<TaskFrameworkSelfTestResult>();
        await RunCheckAsync("registry-duplicate-rejected", () =>
        {
            var registry = new TaskKindRegistry().Register(Kind("a"));
            ExpectThrows<InvalidOperationException>(() => registry.Register(Kind("a")));
            return Task.CompletedTask;
        }, results, cancellationToken).ConfigureAwait(false);

        await RunCheckAsync("plan-sets-ready-plan-without-executor", async () =>
        {
            var executor = new FakeExecutor();
            var kernel = BuildKernel(executor, new FakePreflight { Ready = true, Plan = new TaskBudgetPlan { WithinBudget = true, EstimatedInputChars = 10, MaxInputChars = 100 } });
            var response = await kernel.PlanAsync(Request("a")).ConfigureAwait(false);
            Expect(response.Ok && response.State == TaskStates.Planned, "plan state");
            Expect(response.Plan?.MaxInputChars == 100, "plan budget");
            Expect(executor.Calls == 0, "executor should not run during plan");
        }, results, cancellationToken).ConfigureAwait(false);

        await RunCheckAsync("run-invokes-executor-and-records-success", async () =>
        {
            var executor = new FakeExecutor { Result = TaskExecutionResult.Succeeded("ok") };
            var kernel = BuildKernel(executor, new FakePreflight { Ready = true });
            var response = await kernel.RunAsync(Request("a")).ConfigureAwait(false);
            Expect(response.Ok && response.State == TaskStates.Succeeded, "run state");
            Expect(executor.Calls == 1, "executor calls");
            var loaded = await kernel.GetAsync(response.TaskId).ConfigureAwait(false);
            Expect(loaded.Ok && loaded.State == TaskStates.Succeeded, "stored record");
        }, results, cancellationToken).ConfigureAwait(false);

        await RunCheckAsync("preflight-blocked-skips-executor", async () =>
        {
            var executor = new FakeExecutor();
            var kernel = BuildKernel(executor, new FakePreflight
            {
                Ready = false,
                Check = new TaskCheck { Name = "preflight", Ok = false, Code = TaskErrorCodes.PreflightFailed, Message = "blocked", },
                Next = "fix it",
            });
            var response = await kernel.RunAsync(Request("a")).ConfigureAwait(false);
            Expect(!response.Ok && response.State == TaskStates.Failed, "blocked state");
            Expect(response.Error?.Code == TaskErrorCodes.PreflightFailed, "blocked error");
            Expect(executor.Calls == 0, "executor should not run after block");
        }, results, cancellationToken).ConfigureAwait(false);

        await RunCheckAsync("executor-exception-maps-failed", async () =>
        {
            var executor = new FakeExecutor { Throw = new InvalidOperationException("boom") };
            var kernel = BuildKernel(executor, new FakePreflight { Ready = true });
            var response = await kernel.RunAsync(Request("a")).ConfigureAwait(false);
            Expect(!response.Ok && response.State == TaskStates.Failed, "failed state");
            Expect(response.Error?.Code == TaskErrorCodes.ExecutorFailed, "executor error code");
        }, results, cancellationToken).ConfigureAwait(false);

        return results;
    }

    private static async ValueTask RunCheckAsync(
        string name,
        Func<Task> check,
        List<TaskFrameworkSelfTestResult> results,
        CancellationToken cancellationToken)
    {
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            await check().ConfigureAwait(false);
            results.Add(new TaskFrameworkSelfTestResult(name, true));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            results.Add(new TaskFrameworkSelfTestResult(name, false, ex.Message));
        }
    }

    private static TaskKernel BuildKernel(ITaskExecutor executor, ITaskPreflightContributor preflight)
    {
        var registry = new TaskKindRegistry().Register(Kind("a", executor.ExecutorId));
        var pipeline = new PreflightPipeline(new[] { preflight }, DefaultTaskBudgetPlanner.Instance);
        return new TaskKernel(registry, new[] { executor }, pipeline, new InMemoryTaskStore());
    }

    private static TaskKindDescriptor Kind(string kind, string executorId = "fake")
        => new()
        {
            Kind = kind,
            Actions = new[] { TaskActions.Run },
            InputSchema = "{}",
            ExecutorId = executorId,
            ExecutionMode = TaskExecutionMode.Sync,
            SideEffect = TaskSideEffect.ReadOnly,
            RequiresPreflight = true,
        };

    private static TaskRequest Request(string kind)
        => new()
        {
            Kind = kind,
            Action = TaskActions.Run,
            Input = JsonSerializer.SerializeToElement(new { value = "test" }),
        };

    private static void Expect(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException("expectation failed:" + message);
    }

    private static void ExpectThrows<T>(Action action) where T : Exception
    {
        try
        {
            action();
        }
        catch (T)
        {
            return;
        }
        throw new InvalidOperationException("expected exception:" + typeof(T).Name);
    }

    private sealed class FakeExecutor : ITaskExecutor
    {
        public string ExecutorId => "fake";
        public TaskExecutionResult? Result { get; init; }
        public Exception? Throw { get; init; }
        public int Calls { get; private set; }

        public ValueTask<TaskExecutionResult> ExecuteAsync(TaskExecutionContext context, CancellationToken cancellationToken)
        {
            Calls++;
            if (Throw is not null) throw Throw;
            return ValueTask.FromResult(Result ?? TaskExecutionResult.Succeeded("ok"));
        }
    }

    private sealed class FakePreflight : ITaskPreflightContributor
    {
        public string Name => "fake-preflight";
        public bool Ready { get; init; } = true;
        public TaskCheck? Check { get; init; }
        public TaskBudgetPlan? Plan { get; init; }
        public string? Next { get; init; }

        public ValueTask<TaskPreflightResult> CheckAsync(TaskPreflightContext context, CancellationToken cancellationToken)
        {
            var checks = Check is null
                ? new[] { new TaskCheck { Name = Name, Ok = Ready } }
                : new[] { Check };
            return ValueTask.FromResult(new TaskPreflightResult
            {
                Ready = Ready,
                Checks = checks,
                Plan = Plan,
                Next = Next,
            });
        }
    }
}

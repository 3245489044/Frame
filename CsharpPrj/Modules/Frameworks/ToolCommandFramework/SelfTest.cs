using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Modules.Frameworks.ToolCommand;

/// <summary>单条自测检查：名称 + 断言体（异常表示失败，由 Runner 统一归一化）。</summary>
public sealed record SelfTestCheck(string Name, Func<CancellationToken, Task> RunAsync);

/// <summary>单条自测结果：保持名称与失败原因，供宿主原样映射 CLI JSON。</summary>
public sealed record SelfTestCheckResult(string Name, bool Ok, string? Error = null, long? DurationMs = null);

/// <summary>按领域分组的自测贡献者结果。</summary>
public sealed record SelfTestContributorResult(string Name, IReadOnlyList<SelfTestCheckResult> Checks);

/// <summary>一次自测套件运行汇总。</summary>
public sealed record SelfTestSuiteResult(
    int Passed,
    int Failed,
    IReadOnlyList<SelfTestCheckResult> Checks,
    IReadOnlyList<SelfTestContributorResult> Contributors);

/// <summary>领域自测贡献者端口：新增检查只需实现此端口并在声明流中分组。</summary>
public interface ISelfTestContributor
{
    string Name { get; }
    ValueTask<IReadOnlyList<SelfTestCheckResult>> RunAsync(CancellationToken cancellationToken);
}

/// <summary>
/// 通用自测执行器：顺序执行贡献者与检查、逐项捕获异常、失败不中断后续项、结果排序与名称保持稳定。
/// 纯调度（BCL-only，无 IO/时钟）；耗时统计由调用方注入 clockMs。
/// </summary>
public sealed class SelfTestRunner
{
    public async ValueTask<SelfTestSuiteResult> RunAsync(
        IEnumerable<ISelfTestContributor> contributors,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(contributors);
        var allChecks = new List<SelfTestCheckResult>();
        var contributorResults = new List<SelfTestContributorResult>();
        foreach (var contributor in contributors)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (contributor is null) continue;
            IReadOnlyList<SelfTestCheckResult> checks;
            try
            {
                checks = await contributor.RunAsync(cancellationToken).ConfigureAwait(false)
                    ?? Array.Empty<SelfTestCheckResult>();
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                checks = new[] { new SelfTestCheckResult(contributor.Name, false, ex.Message) };
            }
            contributorResults.Add(new SelfTestContributorResult(contributor.Name, checks));
            allChecks.AddRange(checks);
        }

        var passed = 0;
        var failed = 0;
        foreach (var check in allChecks)
        {
            if (check.Ok) passed++;
            else failed++;
        }
        return new SelfTestSuiteResult(passed, failed, allChecks, contributorResults);
    }

    public static ValueTask<IReadOnlyList<SelfTestCheckResult>> ExecuteChecksAsync(
        IEnumerable<SelfTestCheck> checks,
        CancellationToken cancellationToken = default,
        Func<long>? clockMs = null)
    {
        ArgumentNullException.ThrowIfNull(checks);
        return new ValueTask<IReadOnlyList<SelfTestCheckResult>>(RunChecksAsync(checks, cancellationToken, clockMs));
    }

    private static async Task<IReadOnlyList<SelfTestCheckResult>> RunChecksAsync(
        IEnumerable<SelfTestCheck> checks,
        CancellationToken cancellationToken,
        Func<long>? clockMs)
    {
        var results = new List<SelfTestCheckResult>();
        foreach (var check in checks)
        {
            if (check is null) continue;
            cancellationToken.ThrowIfCancellationRequested();
            var started = clockMs?.Invoke();
            try
            {
                await check.RunAsync(cancellationToken).ConfigureAwait(false);
                results.Add(new SelfTestCheckResult(check.Name, true,
                    DurationMs: DurationSince(clockMs, started)));
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                results.Add(new SelfTestCheckResult(check.Name, false, ex.Message,
                    DurationSince(clockMs, started)));
            }
        }
        return results;
    }

    private static long? DurationSince(Func<long>? clockMs, long? started)
        => clockMs is null || started is null ? null : Math.Max(0, clockMs() - started.Value);
}

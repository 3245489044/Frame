using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace BackEndDriven.Execution;

/// <summary>执行前置门单次等待结果（事实，不是裁决）。</summary>
public readonly record struct ExecutionStartGateResult(string GateId, bool Ready, string Reason, long WaitedMs);

/// <summary>
/// 执行前置门：命令执行前必须满足的能力就绪条件。
/// <para>语义边界：门只回答「能力是否可消费」，不回答「脚本是否通过」；超时不改判，只可见化。</para>
/// </summary>
public interface IExecutionStartGate
{
    string Id { get; }
    Task WaitAsync(TimeSpan budget, CancellationToken ct);
}

/// <summary>
/// 执行前置门注册表（通用框架件）：宿主注册「就绪事实」，执行入口统一有界等待。
/// <para>宿主只登记事实（如插件自装配任务），等待/超时/可见化归框架；禁在宿主执行路径写 if/wait。</para>
/// </summary>
public static class ExecutionStartGates
{
    private sealed class DelegateGate : IExecutionStartGate
    {
        private readonly Func<Task> _wait;

        public DelegateGate(string id, Func<Task> wait)
        {
            Id = id;
            _wait = wait;
        }

        public string Id { get; }

        public Task WaitAsync(TimeSpan budget, CancellationToken ct) => _wait();
    }

    private static readonly object Sync = new();
    private static readonly List<IExecutionStartGate> Gates = new();

    /// <summary>注册/替换同名门（幂等：宿主可重复登记同一事实）。</summary>
    public static void Register(string id, Func<Task> wait)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentNullException.ThrowIfNull(wait);
        lock (Sync)
        {
            Gates.RemoveAll(g => string.Equals(g.Id, id, StringComparison.Ordinal));
            Gates.Add(new DelegateGate(id, wait));
        }
    }

    /// <summary>移除门（宿主卸载 / 测试清理）。</summary>
    public static void Unregister(string id)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        lock (Sync)
        {
            Gates.RemoveAll(g => string.Equals(g.Id, id, StringComparison.Ordinal));
        }
    }

    /// <summary>
    /// 有界等待全部门：逐门等待；单门超时/异常记事实并继续（不阻断其它门、不改变执行结论）。
    /// </summary>
    public static async Task<IReadOnlyList<ExecutionStartGateResult>> WaitAllAsync(
        TimeSpan budget, CancellationToken ct)
    {
        IExecutionStartGate[] snapshot;
        lock (Sync)
        {
            snapshot = Gates.ToArray();
        }

        var results = new List<ExecutionStartGateResult>(snapshot.Length);
        foreach (var gate in snapshot)
        {
            var sw = Stopwatch.StartNew();
            try
            {
                await gate.WaitAsync(budget, ct).WaitAsync(budget, ct).ConfigureAwait(false);
                results.Add(new ExecutionStartGateResult(gate.Id, true, string.Empty, sw.ElapsedMilliseconds));
            }
            catch (TimeoutException)
            {
                results.Add(new ExecutionStartGateResult(gate.Id, false, "timeout", sw.ElapsedMilliseconds));
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                results.Add(new ExecutionStartGateResult(
                    gate.Id, false, ex.GetType().Name + ": " + ex.Message, sw.ElapsedMilliseconds));
            }
        }

        return results;
    }
}
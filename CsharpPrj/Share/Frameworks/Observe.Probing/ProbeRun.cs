using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;

namespace Share.Observe.Probing;

/// <summary>
/// 一次有界探测的运行器：Begin →（解析目标/采集）→ Expect/Observe/Fail → Complete。
/// <para>
/// <b>核心不变量</b>：
/// 关闭 ⇒ <see cref="ProbeVerdict.Disabled"/>（attempts = 0，绝不 Passed）；
/// 零观测 ⇒ <see cref="ProbeVerdict.NoData"/> + <see cref="ProbeFailureReason.NoObservations"/>（自动补，调用方无法遗漏）；
/// 声明了期望样本集但未覆盖全 ⇒ <see cref="ProbeVerdict.Partial"/> + <see cref="ProbeFailureReason.CoverageShortfall"/>；
/// Passed 的必要条件是期望样本集全部覆盖且无失败。
/// </para>
/// <para>本类只负责运行与结论，不含任何采集实现——采集属各场景适配器（像素/指标/存档）。</para>
/// </summary>
public sealed class ProbeRun : IDisposable
{
    private static long s_serial;

    private readonly List<ProbeObservation> _observations = new();
    private readonly List<string> _expected = new();
    private readonly HashSet<string> _covered = new(StringComparer.Ordinal);
    private readonly Stopwatch _clock = Stopwatch.StartNew();

    private ProbeFailureReason _failure;
    private string? _sourceCode;
    private string? _detail;
    private ProbeRunResult? _result;

    private ProbeRun(string probeId, ProbeTarget target, bool enabled)
    {
        ProbeId = probeId;
        Target = target;
        Enabled = enabled;
        Serial = Interlocked.Increment(ref s_serial);
        if (enabled) Attempts = 1;
    }

    /// <summary>开始一次运行。开启时尝试次数立即记 1（Begin 本身就是一次目标解析尝试）。</summary>
    public static ProbeRun Begin(string probeId, ProbeTarget target, bool enabled = true)
        => new(probeId, target, enabled);

    public string ProbeId { get; }

    public ProbeTarget Target { get; }

    /// <summary>本次运行的进程内唯一序号（≥ 1）。</summary>
    public long Serial { get; }

    public bool Enabled { get; }

    public int Attempts { get; private set; }

    public bool Completed => _result is not null;

    /// <summary>多轮轮询场景记录额外尝试；关闭时不计数。</summary>
    public ProbeRun Attempt()
    {
        if (Enabled) Attempts++;
        return this;
    }

    /// <summary>
    /// 声明期望样本集（**覆盖度**）：Complete 时逐项核对，缺任何一项都不是 Passed。
    /// <para>期望项是观测的 <see cref="ProbeObservation.Name"/>；重复声明自动去重。</para>
    /// </summary>
    public ProbeRun Expect(params string[] names)
    {
        if (Completed) throw new InvalidOperationException("探针已完成，不能再声明期望样本");
        if (!Enabled) return this;
        foreach (var name in names)
        {
            if (string.IsNullOrWhiteSpace(name)) continue;
            if (!_expected.Contains(name, StringComparer.Ordinal)) _expected.Add(name);
        }

        return this;
    }

    /// <summary>加入一条观测；关闭时忽略（结果里不会有观测）。</summary>
    public ProbeRun Observe(string name, ProbeObservationKind kind, double value, string unit, string source = "")
    {
        if (Completed) throw new InvalidOperationException("探针已完成，不能再追加观测");
        if (!Enabled) return this;
        _observations.Add(new ProbeObservation(name, kind, value, unit, source));
        _covered.Add(name);
        return this;
    }

    /// <summary>加入一条观测（已构造好的结构）。</summary>
    public ProbeRun Observe(ProbeObservation observation)
        => Observe(observation.Name, observation.Kind, observation.Value, observation.Unit, observation.Source);

    /// <summary>记录结构化失败；失败后仍可继续追加观测（结果会带部分数据 + 失败）。</summary>
    public ProbeRun Fail(ProbeFailureReason reason, string? detail = null, string? sourceCode = null)
    {
        if (Completed) throw new InvalidOperationException("探针已完成，不能再记录失败");
        if (reason == ProbeFailureReason.None) throw new ArgumentOutOfRangeException(nameof(reason));
        if (_failure == ProbeFailureReason.None)
        {
            _failure = reason;
            _detail = detail;
            _sourceCode = sourceCode;
        }

        return this;
    }

    /// <summary>目标不存在。</summary>
    public ProbeRun TargetMissing(string? detail = null)
        => Fail(ProbeFailureReason.TargetMissing, detail);

    /// <summary>目标存在但未就绪（未接线/零尺寸/未绘制）。</summary>
    public ProbeRun TargetNotReady(string? detail = null)
        => Fail(ProbeFailureReason.TargetNotReady, detail);

    /// <summary>收口：结算结论与证据（幂等；重复调用返回同一结果）。</summary>
    public ProbeRunResult Complete()
    {
        if (_result is not null) return _result;

        var missing = _expected.Where(name => !_covered.Contains(name)).ToArray();
        var failure = _failure;
        ProbeVerdict verdict;

        if (!Enabled)
        {
            verdict = ProbeVerdict.Disabled;
            failure = ProbeFailureReason.Disabled;
        }
        else if (failure != ProbeFailureReason.None)
        {
            verdict = failure is ProbeFailureReason.TargetMissing
                or ProbeFailureReason.TargetNotReady
                or ProbeFailureReason.NoObservations
                ? ProbeVerdict.NoData
                : ProbeVerdict.Failed;
        }
        else if (_observations.Count == 0)
        {
            failure = ProbeFailureReason.NoObservations;
            verdict = ProbeVerdict.NoData;
        }
        else if (missing.Length > 0)
        {
            // 覆盖度不足：有观测但声明的期望样本集没跑全 —— 永不 Passed。
            failure = ProbeFailureReason.CoverageShortfall;
            verdict = ProbeVerdict.Partial;
        }
        else
        {
            verdict = ProbeVerdict.Passed;
        }

        _clock.Stop();
        var evidence = new ProbeEvidence(
            Serial,
            Enabled,
            Attempts,
            _observations.Count,
            _expected.Count,
            _expected.Count - missing.Length,
            _clock.Elapsed.TotalMilliseconds);
        _result = new ProbeRunResult(
            ProbeId,
            Target,
            verdict,
            failure,
            _sourceCode,
            _detail,
            _observations.ToArray(),
            missing,
            evidence);
        return _result;
    }

    /// <summary>作用域收口（忘写 Complete 时也保证结果生成）；结果用 <see cref="Complete"/> 取。</summary>
    public void Dispose() => Complete();
}

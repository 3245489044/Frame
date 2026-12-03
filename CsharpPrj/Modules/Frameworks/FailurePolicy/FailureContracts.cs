#nullable enable

using System;

namespace Modules.Frameworks.FailurePolicy;

/// <summary>
/// 失败键（命名空间 + 主体 + 阶段 + 错误类型）。
/// <para>换键即重置退避：不同主体/阶段/错误类型的失败不得共用同一条退避阶梯。</para>
/// </summary>
public readonly record struct FailureKey
{
    /// <summary>构造失败键；任一为空 ⇒ 抛。</summary>
    /// <param name="keyNamespace">命名空间。</param>
    /// <param name="subject">主体。</param>
    /// <param name="stage">阶段。</param>
    /// <param name="errorType">错误类型（受控词）。</param>
    public FailureKey(string keyNamespace, string subject, string stage, string errorType)
    {
        Require(keyNamespace, nameof(keyNamespace));
        Require(subject, nameof(subject));
        Require(stage, nameof(stage));
        Require(errorType, nameof(errorType));
        Namespace = keyNamespace;
        Subject = subject;
        Stage = stage;
        ErrorType = errorType;
    }

    /// <summary>命名空间。</summary>
    public string Namespace { get; }

    /// <summary>主体。</summary>
    public string Subject { get; }

    /// <summary>阶段。</summary>
    public string Stage { get; }

    /// <summary>错误类型。</summary>
    public string ErrorType { get; }

    /// <inheritdoc />
    public override string ToString() => Namespace + ":" + Subject + "|" + Stage + "|" + ErrorType;

    private static void Require(string value, string name)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new ArgumentException("失败键分量不能为空", name);
        }
    }
}

/// <summary>失败处置动作（受控四态）。</summary>
public enum FailureAction
{
    /// <summary>立即重试（无退避）。</summary>
    RetryNow,

    /// <summary>退避后重试（退避期内抑制）。</summary>
    RetryAfter,

    /// <summary>抑制（永久不再重试；由策略明确产出）。</summary>
    Suppress,

    /// <summary>升级（交给上层处置；本策略不再重试）。</summary>
    Escalate,
}

/// <summary>失败统计（含抑制计数；内核产出）。</summary>
/// <param name="Failures">连续失败次数。</param>
/// <param name="SuppressedRetries">退避期被抑制的发起点数。</param>
/// <param name="RetryNotBeforeMs">下一次允许发起的时刻（0 = 无退避）。</param>
/// <param name="LastFailureMs">最近一次失败时刻（0 = 未失败）。</param>
public readonly record struct FailureStats(
    int Failures, long SuppressedRetries, long RetryNotBeforeMs, long LastFailureMs);

/// <summary>失败策略端口（重试的唯一入口）。</summary>
public interface IFailurePolicy
{
    /// <summary>判定当前是否允许发起（**纯判定**：不改变任何计数）。</summary>
    /// <param name="key">失败键。</param>
    /// <param name="nowMs">当前时刻（单调毫秒）。</param>
    /// <param name="retryAfterMs">距允许发起的剩余毫秒（0 = 现在即可）。</param>
    FailureAction Decide(in FailureKey key, long nowMs, out long retryAfterMs);

    /// <summary>记一次「因退避被抑制」的发起点（抑制计数的唯一写点）。</summary>
    /// <param name="key">失败键。</param>
    void NoteSuppressed(in FailureKey key);

    /// <summary>记一次失败并推进退避。</summary>
    /// <param name="key">失败键。</param>
    /// <param name="nowMs">当前时刻。</param>
    void NoteFailure(in FailureKey key, long nowMs);

    /// <summary>记一次成功（清零该键退避）。</summary>
    /// <param name="key">失败键。</param>
    void NoteSuccess(in FailureKey key);

    /// <summary>该键的统计快照。</summary>
    /// <param name="key">失败键。</param>
    FailureStats Stats(in FailureKey key);
}

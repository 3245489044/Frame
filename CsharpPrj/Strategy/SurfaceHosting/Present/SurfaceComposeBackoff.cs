#nullable enable

using System;
using Modules.Frameworks.FailurePolicy;

namespace Strategy.SurfaceHosting.Present;

/// <summary>
/// 整窗上屏合成的失败退避（K5 适配器：阶梯/抑制计数由内核单源产出）。
/// <para>为什么不能「失败即重投」：每次重投都推进票代次，并与帧合成共用车道预算；
/// 无退避时同一失败会以拍频自激（2026-12-03 复发 R5）。退避期只抑制「再发起」，
/// 仍由周期账输出 <see cref="SuppressedRetries"/>，不静默。</para>
/// <para>本结构只做「失败键文本 → 内核四元组」的投影与转发，不持有第二套阶梯。</para>
/// </summary>
public struct SurfaceComposeBackoff
{
    /// <summary>退避上限（毫秒；由内核策略参数决定，这里仅保留既有常量口径）。</summary>
    public const int MaxDelayMs = 8000;

    private FailurePolicy? _policy;
    private FailureKey _key;
    private string? _failureKeyText;

    /// <summary>连续失败次数（0 = 正常；读内核统计）。</summary>
    public int Failures => _policy is null ? 0 : _policy.Stats(_key).Failures;

    /// <summary>下一次允许发起合成的时刻（<c>TickCount64</c>；0 = 无退避）。</summary>
    public long RetryNotBeforeMs => _policy is null ? 0 : _policy.Stats(_key).RetryNotBeforeMs;

    /// <summary>最近一次失败的键（窗口|阶段|异常类型；空 = 未失败）。</summary>
    public string? FailureKey => _failureKeyText;

    /// <summary>退避期被抑制的发起点数（内核统计）。</summary>
    public long SuppressedRetries => _policy is null ? 0 : _policy.Stats(_key).SuppressedRetries;

    /// <summary>当前时刻是否允许发起合成（纯判定，不改变计数）。</summary>
    public bool CanStart(long nowMs)
        => _policy is null || _policy.Decide(_key, nowMs, out _) == FailureAction.RetryNow;

    /// <summary>记一次失败并推进退避；同键连续失败才升级，换键从 1s 重新计。</summary>
    public void NoteFailure(string failureKey, long nowMs)
    {
        if (string.IsNullOrWhiteSpace(failureKey))
        {
            throw new ArgumentException("失败键不能为空", nameof(failureKey));
        }

        if (!string.Equals(_failureKeyText, failureKey, StringComparison.Ordinal))
        {
            _failureKeyText = failureKey;
            _key = ParseKey(failureKey);
        }

        (_policy ??= new FailurePolicy()).NoteFailure(_key, nowMs);
    }

    /// <summary>记录一次「因退避被抑制」的发起点（抑制计数唯一写点）。</summary>
    public void NoteSuppressed()
    {
        _policy?.NoteSuppressed(_key);
    }

    /// <summary>成功一次即清零（退避只约束连续失败）。</summary>
    public void NoteSuccess()
    {
        if (_policy is not null && _failureKeyText is not null) _policy.NoteSuccess(_key);
        _failureKeyText = null;
    }

    // 域内失败键文本 = 窗口|阶段|错误类型；投影为内核四元组（命名空间固定为 surface.present）。
    private static FailureKey ParseKey(string text)
    {
        var parts = text.Split('|');
        var subject = parts.Length > 0 && parts[0].Length > 0 ? parts[0] : text;
        var stage = parts.Length > 1 && parts[1].Length > 0 ? parts[1] : "present";
        var error = parts.Length > 2 && parts[2].Length > 0 ? parts[2] : "unknown";
        return new FailureKey("surface.present", subject, stage, error);
    }
}


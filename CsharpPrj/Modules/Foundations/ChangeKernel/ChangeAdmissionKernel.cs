using System;
using System.Collections.Generic;
using System.Threading;

namespace Modules.Foundations.ChangeKernel;

/// <summary>
/// 「变化才放行」单槽/多槽闸（**唯一实现**）：把「上次指纹 == 本次指纹就不做事」从各消费方
/// 手写的 <c>_lastFingerprint</c> 字段 + 字符串比较收敛为一处。
/// <para>与 <c>Common.Diagnostics.LogEmissionGate</c> 同构但职责不同：本类只裁决「是否发生变化」，
/// 不决定日志、不落盘、不含时间窗；观测侧需要限频时仍走 <c>LogEmissionGate</c>。</para>
/// <para>判据（可复算）：首见 / 指纹不同 ⇒ <c>true</c>；指纹相同 ⇒ <c>false</c> 且 <see cref="Repeats"/> 自增。
/// 键空间有界：达 <paramref name="capacity"/> 整表清空并计入 <see cref="CapacityClears"/>
/// （非 0 说明键无界，多半把时间戳/bounds 拼进了键）。</para>
/// </summary>
public sealed class ChangeAdmissionGate
{
    private readonly object _gate = new();
    private readonly Dictionary<string, string?> _last = new(StringComparer.Ordinal);
    private readonly int _capacity;
    private long _repeats;
    private long _capacityClears;

    /// <param name="capacity">键槽上限（≤0 视作 64）；超限整表清空。</param>
    public ChangeAdmissionGate(int capacity = 64) => _capacity = capacity > 0 ? capacity : 64;

    /// <summary>累计「指纹未变被拦下」的次数。</summary>
    public long Repeats => Interlocked.Read(ref _repeats);

    /// <summary>因槽位达上限而整表清空的次数（正常负载下应为 0）。</summary>
    public long CapacityClears => Interlocked.Read(ref _capacityClears);

    /// <summary>单槽判定（<paramref name="key"/> 固定为空串）。</summary>
    public bool TryEnter(string? fingerprint) => TryEnter(string.Empty, fingerprint);

    /// <summary>
    /// 判定该键的指纹是否变化：变化/首见 ⇒ <c>true</c> 并记下本次指纹；相同 ⇒ <c>false</c>。
    /// </summary>
    /// <param name="key">受控键（禁含时间戳/坐标等易变值）；空串 = 单槽。</param>
    /// <param name="fingerprint">内容指纹（null 视为一种取值，可与 null 比较）。</param>
    public bool TryEnter(string key, string? fingerprint)
    {
        var slot = key ?? string.Empty;
        lock (_gate)
        {
            if (_last.TryGetValue(slot, out var previous))
            {
                if (string.Equals(previous, fingerprint, StringComparison.Ordinal))
                {
                    Interlocked.Increment(ref _repeats);
                    return false;
                }

                _last[slot] = fingerprint;
                return true;
            }

            if (_last.Count >= _capacity)
            {
                _last.Clear();
                Interlocked.Increment(ref _capacityClears);
            }

            _last[slot] = fingerprint;
            return true;
        }
    }

    /// <summary>清空全部槽与计数（换代/测试边界）。</summary>
    public void Reset()
    {
        lock (_gate) _last.Clear();
        Interlocked.Exchange(ref _repeats, 0);
        Interlocked.Exchange(ref _capacityClears, 0);
    }
}

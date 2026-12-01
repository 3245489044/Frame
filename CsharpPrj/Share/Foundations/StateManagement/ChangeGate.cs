using System;
using Modules.Foundations.ChangeKernel;

namespace Share.StateManagement;

/// <summary>
/// 「变化才放行」单槽/多槽闸（**薄适配**）：判定实现已下沉到 L1
/// <see cref="ChangeAdmissionGate"/>，本类只保留既有公开 API 形态，供既有消费方零改动。
/// <para>与 <c>Common.Diagnostics.LogEmissionGate</c> 同构但职责不同：本类只裁决「是否发生变化」，
/// 不决定日志、不落盘、不含时间窗；观测侧需要限频时仍走 <c>LogEmissionGate</c>。</para>
/// <para>判据（可复算）：首见 / 指纹不同 ⇒ <c>true</c>；指纹相同 ⇒ <c>false</c> 且 <see cref="Repeats"/> 自增。
/// 键空间有界：达 <paramref name="capacity"/> 整表清空并计入 <see cref="CapacityClears"/>
/// （非 0 说明键无界，多半把时间戳/bounds 拼进了键）。</para>
/// </summary>
public sealed class ChangeGate
{
    private readonly ChangeAdmissionGate _inner;

    /// <param name="capacity">键槽上限（≤0 视作 64）；超限整表清空。</param>
    public ChangeGate(int capacity = 64) => _inner = new ChangeAdmissionGate(capacity);

    /// <summary>累计「指纹未变被拦下」的次数。</summary>
    public long Repeats => _inner.Repeats;

    /// <summary>因槽位达上限而整表清空的次数（正常负载下应为 0）。</summary>
    public long CapacityClears => _inner.CapacityClears;

    /// <summary>单槽判定（<paramref name="key"/> 固定为空串）。</summary>
    public bool TryEnter(string? fingerprint) => _inner.TryEnter(fingerprint);

    /// <summary>
    /// 判定该键的指纹是否变化：变化/首见 ⇒ <c>true</c> 并记下本次指纹；相同 ⇒ <c>false</c>。
    /// </summary>
    /// <param name="key">受控键（禁含时间戳/坐标等易变值）；空串 = 单槽。</param>
    /// <param name="fingerprint">内容指纹（null 视为一种取值，可与 null 比较）。</param>
    public bool TryEnter(string key, string? fingerprint) => _inner.TryEnter(key, fingerprint);

    /// <summary>清空全部槽与计数（换代/测试边界）。</summary>
    public void Reset() => _inner.Reset();
}

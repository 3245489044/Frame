namespace Modules.Compute.Streaming;

/// <summary>
/// 键控的「在途/已完成版本 + 失败退避」簿记（唯一实现）：把「这个键当前该不该重建」收成一次查表。
/// <para>只存版本号与帧号，不认识键的空间含义，也不做集合判决（进入/离开由调度器决定）。</para>
/// <para><b>三件事必须同时成立才重建</b>：没有同版本在途、没有同版本已完成、不在失败退避期；
/// 分离判定会让失败的键每帧重试。</para>
/// </summary>
public sealed class VersionedRequestLedger
{
    /// <summary>退避指数上限（2^6 = 64 帧），避免长期失败键把退避窗口推到不可控。</summary>
    public const int MaxBackoffExponent = 6;

    private readonly Dictionary<long, long> _submitted = new();
    private readonly Dictionary<long, long> _completed = new();
    private readonly Dictionary<long, int> _failures = new();
    private readonly Dictionary<long, long> _retryNotBeforeFrame = new();

    public int Count => _completed.Count;

    public IEnumerable<long> CompletedKeys => _completed.Keys;

    public bool HasCompleted(long key, long version) =>
        _completed.TryGetValue(key, out long completedVersion) && completedVersion == version;

    public bool HasSubmitted(long key, long version) =>
        _submitted.TryGetValue(key, out long submittedVersion) && submittedVersion == version;

    public void MarkSubmitted(long key, long version) => _submitted[key] = version;

    /// <summary>完成后的落账：清除同版本在途标记并记下已完成版本（顺序固定，先清在途）。</summary>
    public void MarkCompleted(long key, long version)
    {
        _submitted.Remove(key);
        _completed[key] = version;
    }

    /// <summary>只清在途记录（不动已完成版本）。</summary>
    public void ClearSubmission(long key) => _submitted.Remove(key);

    /// <summary>失效已完成版本（内容已变）；驻留与在途保持原样，等下一轮判决。</summary>
    public void InvalidateCompleted(long key) => _completed.Remove(key);

    /// <summary>该键在 <paramref name="frameIndex"/> 帧是否仍处于失败退避期。</summary>
    public bool IsBackingOff(long key, long frameIndex) =>
        _retryNotBeforeFrame.TryGetValue(key, out long notBefore) && frameIndex < notBefore;

    /// <summary>
    /// 记账一次失败：解除同版本在途标记、累加失败次数、写入指数退避帧号（1→2→4→…→64）。
    /// 返回累计失败次数与本次冷却帧数，供调用方决定是否打日志。
    /// </summary>
    public (int Failures, int CooldownFrames) RecordFailure(long key, long version, long frameIndex)
    {
        if (_submitted.TryGetValue(key, out long submittedVersion) && submittedVersion == version)
            _submitted.Remove(key);

        int failures = (_failures.TryGetValue(key, out int count) ? count : 0) + 1;
        _failures[key] = failures;

        int cooldownFrames = 1 << Math.Min(failures, MaxBackoffExponent);
        _retryNotBeforeFrame[key] = frameIndex + cooldownFrames;
        return (failures, cooldownFrames);
    }

    /// <summary>成功后清除失败与退避记录。</summary>
    public void ClearFailures(long key)
    {
        _failures.Remove(key);
        _retryNotBeforeFrame.Remove(key);
    }

    /// <summary>键彻底离开：在途/已完成/失败/退避全部删账。</summary>
    public void Forget(long key)
    {
        _submitted.Remove(key);
        _completed.Remove(key);
        _failures.Remove(key);
        _retryNotBeforeFrame.Remove(key);
    }

    public void Clear()
    {
        _submitted.Clear();
        _completed.Clear();
        _failures.Clear();
        _retryNotBeforeFrame.Clear();
    }
}

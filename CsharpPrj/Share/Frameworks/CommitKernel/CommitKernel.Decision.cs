using System;
using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;

namespace Share.CommitKernel;

/// <summary>幂等裁决三态（纯函数；身份代数的唯一判定点）。</summary>
public enum CommitDecision
{
    /// <summary>异代（新代重跑）：允许执行。</summary>
    Started = 0,

    /// <summary>同代同摘要：重放首次回执，不重复记账。</summary>
    Replay = 1,

    /// <summary>同代异摘要：真正的载荷篡改，拒绝。</summary>
    PayloadMismatch = 2,

    /// <summary>代际回退：旧代覆盖新代，拒绝（K6）。</summary>
    GenerationRegressed = 3,
}

/// <summary>
/// 身份裁决器（纯函数，零 IO，可独立复算）。
/// <para>规则：<c>incoming &lt; stored</c> ⇒ 回退；<c>incoming &gt; stored</c> ⇒ 新代；
/// 同代同摘要 ⇒ 重放；同代异摘要 ⇒ 载荷篡改。</para>
/// </summary>
public static class CommitDecisionTable
{
    /// <summary>裁决。</summary>
    public static CommitDecision Decide(
        long storedGeneration, string? storedDigest, long incomingGeneration, string? incomingDigest)
    {
        if (incomingGeneration < storedGeneration) return CommitDecision.GenerationRegressed;
        if (incomingGeneration > storedGeneration) return CommitDecision.Started;

        return string.Equals(storedDigest ?? string.Empty, incomingDigest ?? string.Empty, StringComparison.Ordinal)
            ? CommitDecision.Replay
            : CommitDecision.PayloadMismatch;
    }
}

/// <summary>
/// 内容摘要（载荷摘要唯一实现；仅在本内核内比较用，禁作业务键）。
/// </summary>
public static class CommitDigest
{
    /// <summary>计算规范化载荷的 SHA-256（大写十六进制）。</summary>
    public static string Of(string canonicalPayload)
    {
        ArgumentNullException.ThrowIfNull(canonicalPayload);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonicalPayload)));
    }
}

/// <summary>
/// 默认代际分配器：<see cref="IGenerationStore"/> 单源 + 进程内并发闸。
/// <para>重启不回退由 <see cref="IGenerationStore"/> 的持久实现保证；回退写入被拒（抛）。</para>
/// </summary>
public sealed class GenerationAllocator : IGenerationAllocator
{
    private readonly IGenerationStore _store;
    private readonly ConcurrentDictionary<string, object> _gates = new(StringComparer.Ordinal);

    public GenerationAllocator(IGenerationStore store)
        => _store = store ?? throw new ArgumentNullException(nameof(store));

    /// <inheritdoc />
    public long Next(string logicalKey)
    {
        if (string.IsNullOrWhiteSpace(logicalKey))
            throw new ArgumentException("logicalKey 不可为空。", nameof(logicalKey));

        var gate = _gates.GetOrAdd(logicalKey, static _ => new object());
        lock (gate)
        {
            var next = _store.Read(logicalKey) + 1;
            _store.Write(logicalKey, next);
            return next;
        }
    }

    /// <inheritdoc />
    public long Current(string logicalKey)
        => string.IsNullOrWhiteSpace(logicalKey) ? 0 : _store.Read(logicalKey);
}

/// <summary>内存代际存储（测试/装配前替身；生产须换持久实现，禁以内存冒充重启安全）。</summary>
public sealed class InMemoryGenerationStore : IGenerationStore
{
    private readonly ConcurrentDictionary<string, long> _values = new(StringComparer.Ordinal);

    /// <inheritdoc />
    public long Read(string logicalKey) => _values.TryGetValue(logicalKey, out var value) ? value : 0;

    /// <inheritdoc />
    public void Write(string logicalKey, long generation)
    {
        if (!_values.TryAdd(logicalKey, generation))
        {
            var current = _values[logicalKey];
            if (generation < current)
                throw new InvalidOperationException($"代际回退：{logicalKey} 已分配 {current}，拒绝写回 {generation}。");
            _values[logicalKey] = generation;
        }
    }
}

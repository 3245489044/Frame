#nullable enable

using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace Common.Diagnostics;

/// <summary>
/// 聚合声明（G1）：同一事实在窗口内只发 1 行，明细进 artifact。
/// <para>与 <c>dedup</c> 互斥（一次/限频 vs 聚合）；互斥由词表加载器在解析期拒绝。</para>
/// <para>为什么在 BasicMethod：设备面（<see cref="RawDeviceOutputChannel"/>）在同一层就要接到声明层，
/// 不得在 BasicMethod 另写一套窗口（Strategy.SingleImplementation）。</para>
/// </summary>
public sealed class LogAggregateContract
{
    /// <summary>窗口毫秒（必须为正；刷新由下一次 Accept / 进程退场 / 显式 Flush 触发）。</summary>
    public int WindowMs { get; init; } = 1000;

    /// <summary>保留样本条数（可见化，不丢；0 表示只留计数，此时必须 <see cref="Artifact"/>=true）。</summary>
    public int Samples { get; init; } = 3;

    /// <summary>去重维度字段（给 distinct 计数；空 = 只给 count）。</summary>
    public IReadOnlyList<string> Distinct { get; init; } = Array.Empty<string>();

    /// <summary>明细是否落 artifact（聚合不得丢可判明细）。</summary>
    public bool Artifact { get; init; } = true;
}

/// <summary>聚合明细外置结果（artifactRef 的唯一载荷；不可用 ⇒ null，渲染 <c>artifactRef=unavailable</c>）。</summary>
public sealed record LogAggregateArtifact(string Reference, int Bytes, int Lines, string Fingerprint);

/// <summary>
/// 聚合原语（G1）：把「按实例重复发射」压成「窗口末 1 行 + count/distinct/samples」。
/// <para>职责边界：不解析模板、不决定级别、不做字段取值（distinct 文本由调用方按单源格式化后传入）。</para>
/// <para>刷新时机（无定时器、无线程）：① 下一次 Accept 扫描到窗口过期；② 进程退场；③ 宿主显式 <see cref="FlushAll"/>。</para>
/// </summary>
public static class LogAggregatePolicy
{
    /// <summary>单键明细外置上限（防 artifact 无界；超出部分只保留样本与计数）。</summary>
    public const int MaxDetailLines = 5000;

    private sealed class Bucket
    {
        public long WindowStartMs;
        public long Count;
        public readonly List<string> Samples = new();
        public readonly List<string> Details = new();
        public readonly string[] DistinctNames;
        public readonly Dictionary<string, HashSet<string>> Distinct;
        public Action<string>? Emit;
        public Func<IReadOnlyList<string>, LogAggregateArtifact?>? ArtifactWriter;
        public DateTime FirstUtc = DateTime.UtcNow;
        public DateTime LastUtc = DateTime.UtcNow;
        public int WindowMs;
        public int SampleLimit;
        public bool Artifact;

        public Bucket(LogAggregateContract contract)
        {
            WindowMs = contract.WindowMs;
            SampleLimit = contract.Samples;
            Artifact = contract.Artifact;
            DistinctNames = contract.Distinct as string[] ?? [.. contract.Distinct];
            Distinct = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
            foreach (var name in DistinctNames)
            {
                if (!Distinct.ContainsKey(name)) Distinct[name] = new HashSet<string>(StringComparer.Ordinal);
            }
        }
    }

    private static readonly object Gate = new();
    private static readonly Dictionary<string, Bucket> Buckets = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, LogAggregateContract> Declared = new(StringComparer.Ordinal);
    private static bool _exitHookInstalled;

    /// <summary>声明某 msgId 的聚合契约（唯一来源 = 词表 JSON；由加载器登记）。</summary>
    public static void Declare(string msgId, LogAggregateContract contract)
    {
        if (string.IsNullOrEmpty(msgId) || contract is null) return;
        lock (Gate) Declared[msgId] = contract;
    }

    /// <summary>读取已声明契约（未声明 ⇒ false；调用方决定是否直发）。</summary>
    public static bool TryGetContract(string msgId, out LogAggregateContract contract)
    {
        lock (Gate) return Declared.TryGetValue(msgId, out contract!);
    }

    /// <summary>当前窗口内仍在累积的键数（诊断/测试用）。</summary>
    public static int PendingBuckets
    {
        get { lock (Gate) return Buckets.Count; }
    }

    /// <summary>
    /// 接收一个实例项：同 <paramref name="key"/> 并入当前窗口；窗口过期则先把上一窗口发成 1 行。
    /// <paramref name="distinctValues"/> 与 <paramref name="distinctFields"/> 一一对应（顺序即语义）。
    /// </summary>
    public static void Accept(
        LogAggregateContract contract,
        string key,
        IReadOnlyList<string> distinctFields,
        IReadOnlyList<string> distinctValues,
        string renderedMessage,
        Action<string> emit,
        Func<IReadOnlyList<string>, LogAggregateArtifact?>? artifactWriter = null)
    {
        if (contract is null || string.IsNullOrEmpty(key)) return;

        InstallExitHook();

        var nowMs = Environment.TickCount64;
        var expired = new List<Bucket>();

        lock (Gate)
        {
            CollectExpiredLocked(nowMs, expired);

            if (!Buckets.TryGetValue(key, out var bucket))
            {
                bucket = new Bucket(contract);
                bucket.WindowStartMs = nowMs;
                Buckets[key] = bucket;
            }

            bucket.Emit = emit;
            bucket.ArtifactWriter = artifactWriter;
            bucket.WindowMs = contract.WindowMs;
            bucket.Count++;
            bucket.LastUtc = DateTime.UtcNow;

            if (bucket.Samples.Count < bucket.SampleLimit) bucket.Samples.Add(renderedMessage);
            if (bucket.Artifact && bucket.Details.Count < MaxDetailLines) bucket.Details.Add(renderedMessage);

            var count = Math.Min(bucket.DistinctNames.Length, distinctValues.Count);
            for (var i = 0; i < count; i++)
            {
                var name = bucket.DistinctNames[i];
                if (bucket.Distinct.TryGetValue(name, out var set)) set.Add(distinctValues[i]);
            }

            if (nowMs - bucket.WindowStartMs >= bucket.WindowMs)
            {
                Buckets.Remove(key);
                expired.Add(bucket);
            }
        }

        // 锁外渲染/落盘：artifact 是文件 IO，锁内做 IO 会阻塞所有键的 Accept（分析 E10）。
        EmitDetached(expired);
    }

    /// <summary>把当前所有窗口立即发成 1 行（宿主关闭 / 测试边界）。</summary>
    public static void FlushAll()
    {
        var detached = new List<Bucket>();
        lock (Gate)
        {
            foreach (var bucket in Buckets.Values) detached.Add(bucket);
            Buckets.Clear();
        }
        EmitDetached(detached);
    }

    /// <summary>清空全部窗口（测试/批次边界；不发射）。</summary>
    public static void Reset()
    {
        lock (Gate)
        {
            Buckets.Clear();
            Declared.Clear();
        }
    }

    private static void InstallExitHook()
    {
        if (_exitHookInstalled) return;
        _exitHookInstalled = true;
        AppDomain.CurrentDomain.ProcessExit += static (_, _) => FlushAll();
    }

    private static void CollectExpiredLocked(long nowMs, List<Bucket> expired)
    {
        List<string>? keys = null;
        foreach (var pair in Buckets)
        {
            if (nowMs - pair.Value.WindowStartMs < pair.Value.WindowMs) continue;
            (keys ??= new List<string>()).Add(pair.Key);
        }

        if (keys is null) return;
        foreach (var key in keys)
        {
            if (!Buckets.Remove(key, out var bucket)) continue;
            expired.Add(bucket);
        }
    }

    /// <summary>锁外逐桶渲染并发射（Compose 含 artifact 文件 IO，不得持有 <see cref="Gate"/>）。</summary>
    private static void EmitDetached(List<Bucket> buckets)
    {
        foreach (var bucket in buckets)
        {
            if (bucket.Count <= 0) continue;
            var emit = bucket.Emit;
            if (emit is null) continue;

            string text;
            try { text = Compose(bucket); }
            catch { continue; }

            try { emit(text); } catch { /* 观测失败不得影响业务主链 */ }
        }
    }

    /// <summary>窗口末正文：首样本 + 计数/去重/样本/artifact 引用（单行，可被 Measure-LogVolume 解析）。</summary>
    private static string Compose(Bucket bucket)
    {
        var builder = new StringBuilder();
        builder.Append(bucket.Samples.Count > 0 ? bucket.Samples[0] : "(no-sample)");
        builder.Append(" | aggregate count=").Append(bucket.Count);

        foreach (var field in bucket.DistinctNames)
        {
            if (!bucket.Distinct.TryGetValue(field, out var set)) continue;
            builder.Append(' ').Append(field).Append('=')
                .Append(set.Count.ToString(CultureInfo.InvariantCulture));
        }

        builder.Append(" samples=").Append(bucket.Samples.Count)
            .Append(" windowMs=").Append(bucket.WindowMs)
            .Append(" firstSeen=").Append(bucket.FirstUtc.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture))
            .Append(" lastSeen=").Append(bucket.LastUtc.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture));

        if (bucket.Artifact && bucket.Details.Count > 0)
        {
            LogAggregateArtifact? artifact = null;
            try { artifact = bucket.ArtifactWriter?.Invoke(bucket.Details); } catch { artifact = null; }
            // 外置失败必须可见（不得静默丢明细）。
            builder.Append(artifact is null
                ? " artifactRef=unavailable"
                : " artifactRef=" + artifact.Reference + " bytes=" + artifact.Bytes + " lines=" + artifact.Lines
                  + " sha256=" + artifact.Fingerprint);
        }

        return builder.ToString();
    }
}

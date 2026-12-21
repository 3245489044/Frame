#nullable enable

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using DataCenter.Protocol.Projection;
using Share.StateManagement;

namespace DataCenter.Core.ReadModel;

/// <summary>
/// 读模型宿主（唯一读面）：<c>ReadAsync&lt;T&gt;</c> = 取版本 → 缓存命中/回源 → 前后版本一致才写缓存 → 五态结果。
/// <para>
/// 缓存复用 <see cref="VersionedSnapshotCache{TValue}"/>（每模型一个实例；owner 维度隔离；无全局锁）。
/// </para>
/// </summary>
public sealed class ReadModelHost
{
    private static readonly IReadOnlyDictionary<string, string?> EmptyArgs =
        new Dictionary<string, string?>(StringComparer.Ordinal);

    private readonly ReadModelRegistry _registry;
    private readonly ConcurrentDictionary<string, VersionedSnapshotCache<object>> _caches =
        new(StringComparer.Ordinal);

    /// <summary>
    /// 仅 None + 未提供正 TTL 时完全绕过缓存；其他版本源可在版本不变时复用，null TTL 表示不按时间过期。
    /// </summary>
    private static bool CacheEnabled(ReadModelSpec spec)
        => spec.Version != ReadModelVersionMode.None || spec.TtlMs is > 0;

    /// <summary>
    /// 参数指纹（键序稳定；长度前缀编码，避免键/值中的分隔符造成碰撞；null/空参数 ⇒ 空串）。
    /// </summary>
    private static string ArgsHashOf(IReadOnlyDictionary<string, string?>? args)
    {
        if (args is null || args.Count == 0) return string.Empty;
        var builder = new StringBuilder();
        foreach (var pair in args.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            AppendLengthPrefixed(builder, pair.Key);
            AppendLengthPrefixed(builder, pair.Value);
        }
        return builder.ToString();
    }

    private static void AppendLengthPrefixed(StringBuilder builder, string? value)
    {
        builder.Append(value is null ? -1 : value.Length).Append(':');
        if (value is not null)
            builder.Append(value);
        builder.Append(';');
    }

    public ReadModelHost(ReadModelRegistry registry)
        => _registry = registry ?? throw new ArgumentNullException(nameof(registry));

    /// <summary>按模型 id 读（owner 必填：缓存按 owner 隔离，禁跨 owner 串源）。</summary>
    public async Task<ReadOutcome<T>> ReadAsync<T>(
        string modelId,
        IReadOnlyDictionary<string, string?>? args,
        object owner,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(owner);

        if (!_registry.TryGet(modelId, out var spec, out var projector, out var probe, out var readinessProbe))
            return ReadOutcome<T>.NotAttached("readmodel.not-registered:" + (modelId ?? string.Empty));

        if (!IsReady(readinessProbe, owner))
            return ReadOutcome<T>.NotAttached("readmodel.source-not-ready:" + spec.ModelId);

        var version = ReadModelVersionProbe.Resolve(spec, probe, owner);
        var cacheEnabled = CacheEnabled(spec);
        var cache = cacheEnabled
            ? _caches.GetOrAdd(spec.ModelId, _ => new VersionedSnapshotCache<object>(spec.TtlMs))
            : null;
        // 参数指纹字符串是稳定值键；owner 的 string/值类型按值共享，其他 owner 由缓存弱表隔离。
        var cacheKey = ArgsHashOf(args);

        if (cache is not null && cache.TryGet(owner, cacheKey, version, out var cached))
            return cached is T typed
                ? ReadOutcome<T>.Ok(typed)
                : ReadOutcome<T>.Violation("readmodel.type-mismatch:" + spec.ModelId);

        ReadOutcome<object> projected;
        try
        {
            projected = await projector
                .ProjectAsync(new ReadModelContext(spec, args ?? EmptyArgs, owner, version), cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return ReadOutcome<T>.Violation("readmodel.project-failed:" + spec.ModelId + ":" + ex.GetType().Name);
        }

        switch (projected.Kind)
        {
            case ReadOutcomeKind.Empty:
                return ReadOutcome<T>.Empty();
            case ReadOutcomeKind.NotAttached:
                return ReadOutcome<T>.NotAttached(projected.Diagnostic ?? "readmodel.not-attached:" + spec.ModelId);
            case ReadOutcomeKind.Stale:
                return projected.Value is T staleValue
                    ? ReadOutcome<T>.Stale(staleValue, projected.Diagnostic ?? "readmodel.stale:" + spec.ModelId)
                    : ReadOutcome<T>.Violation("readmodel.type-mismatch:" + spec.ModelId);
            case ReadOutcomeKind.Violation:
                return ReadOutcome<T>.Violation(projected.Diagnostic ?? "readmodel.violation:" + spec.ModelId);
        }

        if (projected.Value is null)
            return ReadOutcome<T>.Violation("readmodel.null-value:" + spec.ModelId);
        if (projected.Value is not T value)
            return ReadOutcome<T>.Violation("readmodel.type-mismatch:" + spec.ModelId);

        var after = ReadModelVersionProbe.Resolve(spec, probe, owner);
        if (after != version)
            return ReadOutcome<T>.Stale(value, "readmodel.version-changed:" + spec.ModelId);
        if (!IsReady(readinessProbe, owner))
            return ReadOutcome<T>.Stale(value, "readmodel.source-not-ready:" + spec.ModelId);

        cache?.Put(owner, cacheKey, version, value);
        return ReadOutcome<T>.Ok(value);
    }

    /// <summary>失效指定模型缓存（能力/装配跃迁后可定向清理；下一读重新投影）。</summary>
    public void Invalidate(string modelId)
    {
        if (string.IsNullOrWhiteSpace(modelId)) return;
        _caches.TryRemove(modelId.Trim(), out _);
    }

    /// <summary>失效全部读模型缓存。</summary>
    public void InvalidateAll() => _caches.Clear();

    private static bool IsReady(Func<object, bool>? readinessProbe, object owner)
    {
        if (readinessProbe is null) return true;
        try
        {
            return readinessProbe(owner);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>指定 owner 最近一次读是否命中缓存（遥测/诊断口径；无 owner 级汇总）。</summary>
    public bool WasCacheHit(string modelId, object owner)
        => WasCacheHit(modelId, owner, null);

    /// <summary>指定 owner + 参数最近一次读是否命中缓存（参数参与键 ⇒ 必须按同参数查询）。</summary>
    public bool WasCacheHit(string modelId, object owner, IReadOnlyDictionary<string, string?>? args)
        => !string.IsNullOrWhiteSpace(modelId)
           && owner is not null
           && _caches.TryGetValue(modelId.Trim(), out var cache)
           && cache.LastHit(owner, ArgsHashOf(args));
}

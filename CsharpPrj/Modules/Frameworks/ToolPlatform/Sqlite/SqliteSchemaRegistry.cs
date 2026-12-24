using System;
using System.Collections.Generic;
using System.Linq;

namespace Modules.Frameworks.ToolPlatform;

/// <summary>SQLite 域 schema 登记表：同 SchemaId 唯一登记，禁止重复注册冲突；本层只做登记与只读查询。</summary>
public static class SqliteSchemaRegistry
{
    private static readonly object Gate = new();
    private static readonly Dictionary<string, SqliteSchemaRegistration> Registrations = new(StringComparer.Ordinal);

    /// <summary>登记一个 schema；SchemaId 重复或字段不完整即抛（显式失败，不静默覆盖）。</summary>
    public static void Register(SqliteSchemaRegistration registration)
    {
        var normalized = Normalize(registration);
        lock (Gate)
        {
            if (Registrations.ContainsKey(normalized.SchemaId))
                throw new InvalidOperationException($"SQLite schema 已登记：{normalized.SchemaId}");
            Registrations[normalized.SchemaId] = normalized;
        }
    }

    /// <summary>
    /// 幂等登记：同 SchemaId 已存在且声明完全一致时返回既有登记；声明冲突（版本/表/资源）显式抛错。
    /// <para>供静态构造/多宿主并发初始化使用，替代 TryGet+Register 的裸竞态写法。</para>
    /// </summary>
    public static SqliteSchemaRegistration RegisterOrGet(SqliteSchemaRegistration registration)
    {
        var normalized = Normalize(registration);
        lock (Gate)
        {
            if (!Registrations.TryGetValue(normalized.SchemaId, out var existing))
            {
                Registrations[normalized.SchemaId] = normalized;
                return normalized;
            }
            if (!Equivalent(existing, normalized))
                throw new InvalidOperationException(
                    $"SQLite schema 冲突登记：{normalized.SchemaId}（已登记 v{existing.Version}/{existing.ExpectedTables.Count} 表，新声明 v{normalized.Version}/{normalized.ExpectedTables.Count} 表）。");
            return existing;
        }
    }

    /// <summary>按 SchemaId 查询已登记 schema。</summary>
    public static bool TryGet(string schemaId, out SqliteSchemaRegistration? registration)
    {
        if (string.IsNullOrWhiteSpace(schemaId))
        {
            registration = null;
            return false;
        }
        lock (Gate)
        {
            if (Registrations.TryGetValue(schemaId.Trim(), out var found))
            {
                registration = found;
                return true;
            }
            registration = null;
            return false;
        }
    }

    /// <summary>要求指定 schema 已登记；未登记显式抛错（禁止调用方保留静默 fallback 清单）。</summary>
    public static SqliteSchemaRegistration Require(string schemaId)
    {
        if (string.IsNullOrWhiteSpace(schemaId))
            throw new ArgumentException("SchemaId 不能为空。", nameof(schemaId));
        if (TryGet(schemaId, out var registration) && registration is not null)
            return registration;
        throw new InvalidOperationException(
            $"SQLite schema 未登记：{schemaId.Trim()}（须在启动/宿主初始化时登记对应 schema pack）。");
    }

    /// <summary>全部已登记 schema 快照（按 SchemaId 序数排序，供迁移/校验对账）。</summary>
    public static IReadOnlyList<SqliteSchemaRegistration> Registered()
    {
        lock (Gate)
        {
            return Registrations.Values.OrderBy(item => item.SchemaId, StringComparer.Ordinal).ToArray();
        }
    }

    private static SqliteSchemaRegistration Normalize(SqliteSchemaRegistration registration)
    {
        ArgumentNullException.ThrowIfNull(registration);
        if (string.IsNullOrWhiteSpace(registration.SchemaId))
            throw new ArgumentException("SchemaId 不能为空。", nameof(registration));
        if (registration.Version <= 0)
            throw new ArgumentOutOfRangeException(nameof(registration), "Schema 版本必须为正整数。");
        var hasAssembly = registration.ResourceAssembly is not null;
        var hasPrefix = !string.IsNullOrWhiteSpace(registration.ResourcePrefix);
        if (hasAssembly != hasPrefix)
            throw new ArgumentException("ResourceAssembly 与 ResourcePrefix 必须同时提供或同时为空。", nameof(registration));
        if (registration.ExpectedTables is null || registration.ExpectedTables.Count == 0)
            throw new ArgumentException("ExpectedTables 不能为空。", nameof(registration));

        return registration with
        {
            SchemaId = registration.SchemaId.Trim(),
            ResourcePrefix = hasPrefix ? registration.ResourcePrefix!.Trim() : null,
            ExpectedTables = registration.ExpectedTables.ToArray(),
        };
    }

    private static bool Equivalent(SqliteSchemaRegistration a, SqliteSchemaRegistration b)
        => a.Version == b.Version
           && ReferenceEquals(a.ResourceAssembly, b.ResourceAssembly)
           && string.Equals(a.ResourcePrefix, b.ResourcePrefix, StringComparison.Ordinal)
           && a.ExpectedTables.SequenceEqual(b.ExpectedTables, StringComparer.Ordinal);
}

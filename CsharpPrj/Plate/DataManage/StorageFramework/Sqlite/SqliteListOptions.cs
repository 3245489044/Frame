using System;

namespace UniversalWorkflowFramework.StorageFramework.Sqlite;

/// <summary>列表查询选项：Limit 钳制 / 默认排序 / 最大上限单点（消除散落硬编码）。</summary>
public sealed class SqliteListOptions
{
    /// <summary>请求上限（≤0 时回落 <see cref="DefaultLimit"/>）。</summary>
    public int Limit { get; init; }

    public int DefaultLimit { get; init; } = 100;

    public int MaxLimit { get; init; } = 500;

    public string? DefaultOrderColumn { get; init; }

    public bool Descending { get; init; } = true;

    /// <summary>次排序键（主排序并列时使用；空 = 不追加）。</summary>
    public string? SecondaryOrderColumn { get; init; }

    public bool SecondaryDescending { get; init; } = true;

    public int Clamp(int limit) => Math.Max(1, Math.Min(MaxLimit, limit <= 0 ? DefaultLimit : limit));

    public int Clamp() => Clamp(Limit);
}

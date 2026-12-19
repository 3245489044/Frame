using System;

namespace UniversalWorkflowFramework.StorageFramework.Sqlite;

/// <summary>列类型（与 SQLite 声明类型的宽松映射；未知声明类型由映射器按需校验）。</summary>
public enum SqliteColumnKind
{
    Text,
    Integer,
    Real,
    Blob,
}

/// <summary>表列描述符：列名 + 类型 + 可空 + 默认值（映射声明面的最小单元）。</summary>
public sealed record SqliteColumn(
    string Name,
    SqliteColumnKind Kind,
    bool Nullable = false,
    object? DefaultValue = null);

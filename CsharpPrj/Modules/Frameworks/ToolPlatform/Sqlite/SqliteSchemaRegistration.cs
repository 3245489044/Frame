using System.Collections.Generic;
using System.Reflection;

namespace Modules.Frameworks.ToolPlatform;

/// <summary>
/// SQLite 域 schema 登记：schema 标识、版本、内嵌资源位置（可选）与期望表清单的唯一声明形态。
/// <para>表清单真源由此派生的迁移/校验消费（DB-4 接入），避免在多个校验点重复硬编码表名。
/// code-defined schema（DDL 不来自内嵌 SQL 资源）的 <see cref="ResourceAssembly"/> 与 <see cref="ResourcePrefix"/> 同为 null。</para>
/// </summary>
public sealed record SqliteSchemaRegistration(
    string SchemaId,
    int Version,
    Assembly? ResourceAssembly,
    string? ResourcePrefix,
    IReadOnlyList<string> ExpectedTables);

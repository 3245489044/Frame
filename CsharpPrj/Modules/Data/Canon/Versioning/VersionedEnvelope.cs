using System;
using System.Collections.Generic;

namespace Modules.Canon;

/// <summary>版本化载荷信封：读侧先判版本再解释，未知版本显式拒绝。</summary>
public readonly record struct VersionedEnvelope(int SchemaVersion, string PayloadJson, string? Digest = null);

/// <summary>
/// 版本化读取的唯一实现：比较与拒绝策略委托 <see cref="SchemaVersionGate"/>，禁在调用点重写一套。
/// <para>Supported ⇒ 直接解析；Legacy ⇒ 必须命中迁移器（缺失即拒绝，不回落默认值）；Unknown ⇒ 抛 <c>schema-unknown</c>。</para>
/// </summary>
public static class VersionedRead
{
    /// <summary>按信封版本判定（三态 + 原因码）。</summary>
    public static SchemaVersionDecision Decide(
        VersionedEnvelope envelope, int currentVersion, int minSupportedVersion)
        => SchemaVersionGate.Decide(envelope.SchemaVersion, currentVersion, minSupportedVersion);

    /// <summary>按裸版本号判定（无载荷调用点复用同一裁决）。</summary>
    public static SchemaVersionDecision Decide(int schemaVersion, int currentVersion, int minSupportedVersion)
        => SchemaVersionGate.Decide(schemaVersion, currentVersion, minSupportedVersion);

    /// <summary>先判版本再解析：未知版本显式拒绝；旧版本缺迁移器同样拒绝（不静默按当前版解释）。</summary>
    public static T Read<T>(
        VersionedEnvelope envelope,
        int currentVersion,
        int minSupportedVersion,
        Func<string, T> parse,
        IReadOnlyDictionary<int, Func<string, T>>? migrators = null)
    {
        ArgumentNullException.ThrowIfNull(parse);

        switch (Decide(envelope, currentVersion, minSupportedVersion).Verdict)
        {
            case SchemaVersionVerdict.Supported:
                return parse(envelope.PayloadJson);
            case SchemaVersionVerdict.Legacy:
                if (migrators is not null && migrators.TryGetValue(envelope.SchemaVersion, out var migrate))
                    return migrate(envelope.PayloadJson);
                throw new InvalidOperationException("legacy-migrator-missing:" + envelope.SchemaVersion);
            default:
                throw new InvalidOperationException("schema-unknown:" + envelope.SchemaVersion);
        }
    }
}

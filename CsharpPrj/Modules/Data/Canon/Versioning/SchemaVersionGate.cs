namespace Modules.Canon;

/// <summary>模式版本判定三态。</summary>
public enum SchemaVersionVerdict
{
    /// <summary>与当前版本一致。</summary>
    Supported = 0,

    /// <summary>旧版本但仍在支持区间（可读迁移）。</summary>
    Legacy = 1,

    /// <summary>未知版本（过新或过旧；显式拒绝）。</summary>
    Unknown = 2,
}

/// <summary>版本门裁决：三态 + 原因码（<see cref="CanonCodes"/>）。</summary>
public readonly record struct SchemaVersionDecision(SchemaVersionVerdict Verdict, string Reason)
{
    /// <summary>是否可读取（Supported/Legacy）。</summary>
    public bool IsReadable => Verdict != SchemaVersionVerdict.Unknown;
}

/// <summary>
/// 版本门（唯一判定点）：声明件/绑定索引的 schema 版本只在此裁决。
/// <para>纪律：未知版本显式拒绝，禁回落默认（静默默认 = 把「不认识」伪装成「可用」）。</para>
/// </summary>
public static class SchemaVersionGate
{
    /// <summary>按当前声明件版本判定。</summary>
    public static SchemaVersionDecision Decide(int version)
        => Decide(version, CanonSchema.CurrentDeclarationVersion, CanonSchema.MinSupportedDeclarationVersion);

    /// <summary>按给定区间判定：<paramref name="version"/> 高于当前或低于最低 ⇒ Unknown。</summary>
    public static SchemaVersionDecision Decide(int version, int currentVersion, int minSupportedVersion)
    {
        if (currentVersion < minSupportedVersion)
        {
            throw new ArgumentOutOfRangeException(
                nameof(currentVersion), currentVersion, "当前版本不得低于最低支持版本。");
        }

        if (version > currentVersion || version < minSupportedVersion)
        {
            return new SchemaVersionDecision(
                SchemaVersionVerdict.Unknown, CanonCodes.SchemaUnknown + ":" + version);
        }

        if (version < currentVersion)
        {
            return new SchemaVersionDecision(
                SchemaVersionVerdict.Legacy, CanonCodes.SchemaLegacy + ":" + version);
        }

        return new SchemaVersionDecision(SchemaVersionVerdict.Supported, CanonCodes.Ok);
    }
}

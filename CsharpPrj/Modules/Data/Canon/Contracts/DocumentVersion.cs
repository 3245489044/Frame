namespace Modules.Canon;

/// <summary>
/// 文档版本坐标：<c>(Seq, Revision, Digest, SchemaVersion)</c>。
/// <para><see cref="Seq"/> 管时间轴（单调序），<see cref="Revision"/> 管行并发，<see cref="Digest"/> 只做内容相等判定，不单独承担并发判据。</para>
/// </summary>
public readonly record struct DocumentVersion(long Seq, long Revision, string Digest, int SchemaVersion)
{
    /// <summary>初始坐标（新实体）；Digest 为空表示「尚无内容」。</summary>
    public static DocumentVersion Initial(int schemaVersion = CanonSchema.CurrentDeclarationVersion)
        => new(0, 0, string.Empty, schemaVersion);

    /// <summary>内容是否相同（Digest 相等且模式版本相等；Seq/Revision 不参与）。</summary>
    public bool IsSameContent(DocumentVersion other)
        => SchemaVersion == other.SchemaVersion
           && string.Equals(Digest ?? string.Empty, other.Digest ?? string.Empty, StringComparison.Ordinal);

    /// <summary>是否是更新的快照（仅比较 Seq；相等 ⇒ false）。</summary>
    public bool IsNewerThan(DocumentVersion other) => Seq > other.Seq;

    /// <summary>是否可作提交基准（Digest 非空）。</summary>
    public bool IsUsableBase => !string.IsNullOrWhiteSpace(Digest);
}

/// <summary>文档定位：<c>(LevelId, Key, Version)</c>；用于提交基准与诊断定位。</summary>
public readonly record struct DocumentLocator(string LevelId, string Key, DocumentVersion Version)
{
    /// <summary>是否已构造（层/键非空）。</summary>
    public bool IsEmpty => string.IsNullOrWhiteSpace(LevelId) || string.IsNullOrWhiteSpace(Key);
}

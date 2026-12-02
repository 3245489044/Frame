namespace Modules.Canon;

/// <summary>
/// 层声明：层 Id + 父层 + 归属边 + 呈现序。
/// <para>层集是本框架的一等维度：根层恰 1 个，子层必须声明父层，归属边必须是已声明的包含类关系。</para>
/// </summary>
public sealed record LevelDeclaration(
    string LevelId,
    string? ParentLevelId,
    string? ContainsEdgeType,
    int Order,
    int SchemaVersion = CanonSchema.CurrentDeclarationVersion)
{
    /// <summary>是否根层（无父层）。</summary>
    public bool IsRoot => string.IsNullOrWhiteSpace(ParentLevelId);
}

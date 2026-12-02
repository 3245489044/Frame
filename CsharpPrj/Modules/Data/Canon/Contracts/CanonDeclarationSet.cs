namespace Modules.Canon;

/// <summary>
/// 声明集（生成物 DTO）：层 + 实体类型 + 关系类型。
/// <para>来源 = 声明面（树形/引用/UI 轴）经生成器产出的快照；本类型不解析任何声明文件。</para>
/// </summary>
public sealed record CanonDeclarationSet(
    string Schema,
    IReadOnlyList<LevelDeclaration> Levels,
    IReadOnlyList<EntityTypeDeclaration> EntityTypes,
    IReadOnlyList<RelationTypeDeclaration> RelationTypes)
{
    /// <summary>空声明集（schema 合规但无内容；<see cref="CanonCatalog"/> 会判为不可用）。</summary>
    public static CanonDeclarationSet Empty { get; } = new(
        CanonSchema.DeclarationSchema,
        Array.Empty<LevelDeclaration>(),
        Array.Empty<EntityTypeDeclaration>(),
        Array.Empty<RelationTypeDeclaration>());
}

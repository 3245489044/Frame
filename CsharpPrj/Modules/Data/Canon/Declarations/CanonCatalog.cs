namespace Modules.Canon;

/// <summary>
/// 声明目录（不可变快照，装配期构建、运行期只读）：层集 / 实体类型 / 关系类型的唯一裁决点。
/// <para>四问：<see cref="TryLevel"/>（层是否存在）、<see cref="TryEntityType"/>（分类是否存在）、
/// <see cref="TryRelation"/>（边是否已声明）、<see cref="EntityTypesOfLevel"/>（层内分类序）。</para>
/// <para>纪律：声明非法 ⇒ 不产出半可用目录（<see cref="TryBuild"/> 返回 false）；未声明一律 false，禁回落默认。</para>
/// </summary>
public sealed partial class CanonCatalog
{
    private readonly Dictionary<string, LevelDeclaration> _byLevel;
    private readonly Dictionary<string, EntityTypeDeclaration> _byKind;
    private readonly Dictionary<string, RelationTypeDeclaration> _byEdge;
    private readonly Dictionary<string, EntityTypeDeclaration[]> _kindsByLevel;
    private readonly Dictionary<string, LevelDeclaration[]> _childrenByLevel;
    private readonly Dictionary<string, string> _levelOfKind;

    private CanonCatalog(CanonDeclarationSet set)
    {
        Schema = set.Schema;
        Levels = set.Levels
            .OrderBy(level => level.Order)
            .ThenBy(level => level.LevelId, StringComparer.Ordinal)
            .ToArray();
        EntityTypes = set.EntityTypes
            .OrderBy(type => type.Order)
            .ThenBy(type => type.Kind, StringComparer.Ordinal)
            .ToArray();
        Relations = set.RelationTypes
            .OrderBy(relation => relation.Edge, StringComparer.Ordinal)
            .ToArray();

        _byLevel = Levels.ToDictionary(level => level.LevelId, StringComparer.Ordinal);
        _byKind = EntityTypes.ToDictionary(type => type.Kind, StringComparer.Ordinal);
        _byEdge = Relations.ToDictionary(relation => relation.Edge, StringComparer.Ordinal);
        _kindsByLevel = EntityTypes
            .GroupBy(type => type.LevelId, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.ToArray(), StringComparer.Ordinal);
        _childrenByLevel = Levels
            .Where(level => !level.IsRoot)
            .GroupBy(level => level.ParentLevelId!, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.ToArray(), StringComparer.Ordinal);
        _levelOfKind = EntityTypes.ToDictionary(type => type.Kind, type => type.LevelId, StringComparer.Ordinal);
    }

    /// <summary>声明集 schema（= <see cref="CanonSchema.DeclarationSchema"/>）。</summary>
    public string Schema { get; }

    /// <summary>全部层（呈现序：Order → LevelId）。</summary>
    public IReadOnlyList<LevelDeclaration> Levels { get; }

    /// <summary>全部实体类型（分类序：Order → Kind）。</summary>
    public IReadOnlyList<EntityTypeDeclaration> EntityTypes { get; }

    /// <summary>全部关系类型（边名序）。</summary>
    public IReadOnlyList<RelationTypeDeclaration> Relations { get; }

    /// <summary>唯一根层 Id（无根 ⇒ 空串；构建成功时必非空）。</summary>
    public string RootLevelId => Levels.FirstOrDefault(level => level.IsRoot)?.LevelId ?? string.Empty;

    /// <summary>按 Id 取层声明（未声明 ⇒ false）。</summary>
    public bool TryLevel(string? levelId, out LevelDeclaration level)
    {
        level = null!;
        if (string.IsNullOrWhiteSpace(levelId)) return false;
        return _byLevel.TryGetValue(levelId.Trim(), out level!);
    }

    /// <summary>按 kind 取分类声明（未声明 ⇒ false）。</summary>
    public bool TryEntityType(string? kind, out EntityTypeDeclaration declaration)
    {
        declaration = null!;
        if (string.IsNullOrWhiteSpace(kind)) return false;
        return _byKind.TryGetValue(kind.Trim(), out declaration!);
    }

    /// <summary>按边名取关系声明（未声明 ⇒ false）。</summary>
    public bool TryRelation(string? edge, out RelationTypeDeclaration relation)
    {
        relation = null!;
        if (string.IsNullOrWhiteSpace(edge)) return false;
        return _byEdge.TryGetValue(edge.Trim(), out relation!);
    }

    /// <summary>边是否已在关系词表声明。</summary>
    public bool IsDeclaredEdge(string? edge) => TryRelation(edge, out _);

    /// <summary>kind 所属层（未声明 ⇒ null）。</summary>
    public string? LevelOfKind(string? kind)
        => !string.IsNullOrWhiteSpace(kind) && _levelOfKind.TryGetValue(kind.Trim(), out var level) ? level : null;

    /// <summary>层的子层（按呈现序；无子层 ⇒ 空表）。</summary>
    public IReadOnlyList<LevelDeclaration> ChildrenOf(string? levelId)
        => !string.IsNullOrWhiteSpace(levelId) && _childrenByLevel.TryGetValue(levelId.Trim(), out var children)
            ? children
            : Array.Empty<LevelDeclaration>();

    /// <summary>层的分类集（按分类序；未声明层 ⇒ 空表）。</summary>
    public IReadOnlyList<EntityTypeDeclaration> EntityTypesOfLevel(string? levelId)
        => !string.IsNullOrWhiteSpace(levelId) && _kindsByLevel.TryGetValue(levelId.Trim(), out var kinds)
            ? kinds
            : Array.Empty<EntityTypeDeclaration>();

    /// <summary>实体身份的层是否与分类声明一致（未声明 kind ⇒ false）。</summary>
    public bool MatchesIdentity(EntityId id)
        => !id.IsEmpty && LevelOfKind(id.Kind) is { } level
           && string.Equals(level, id.LevelId, StringComparison.Ordinal);
}

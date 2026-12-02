namespace Modules.Canon;

/// <summary>声明目录的构建与层校验（<c>Build</c> 是目录的唯一构造入口）。</summary>
public sealed partial class CanonCatalog
{
    /// <summary>构建目录；声明非法 ⇒ 抛 <see cref="CanonDeclarationException"/>（携带全部故障）。</summary>
    public static CanonCatalog Build(CanonDeclarationSet set)
    {
        if (TryBuild(set, out var catalog, out var faults)) return catalog!;
        throw new CanonDeclarationException(faults);
    }

    /// <summary>非抛式构建（装配/门禁用）；失败时 <paramref name="catalog"/> 为 null。</summary>
    public static bool TryBuild(
        CanonDeclarationSet set,
        out CanonCatalog? catalog,
        out IReadOnlyList<CanonFault> faults)
    {
        faults = Validate(set);
        if (faults.Count > 0)
        {
            catalog = null;
            return false;
        }

        catalog = new CanonCatalog(set);
        return true;
    }

    /// <summary>声明集校验（纯函数；返回全部故障，顺序 = 层 → 分类 → 关系 → 层边）。</summary>
    public static IReadOnlyList<CanonFault> Validate(CanonDeclarationSet set)
    {
        ArgumentNullException.ThrowIfNull(set);

        var faults = new List<CanonFault>();
        if (!string.Equals(set.Schema, CanonSchema.DeclarationSchema, StringComparison.Ordinal))
        {
            faults.Add(new CanonFault(CanonCodes.SchemaUnknown, set.Schema ?? string.Empty));
        }

        var levels = set.Levels ?? Array.Empty<LevelDeclaration>();
        var relations = set.RelationTypes ?? Array.Empty<RelationTypeDeclaration>();
        ValidateLevels(levels, faults);
        var kinds = ValidateEntityTypes(set.EntityTypes, levels, faults);
        ValidateRelations(relations, kinds, faults);
        ValidateLevelEdges(levels, relations, faults);
        return faults;
    }

    private static void ValidateLevels(IReadOnlyList<LevelDeclaration>? levels, List<CanonFault> faults)
    {
        if (levels is null || levels.Count == 0)
        {
            faults.Add(new CanonFault(CanonCodes.LevelEmpty, "no-levels"));
            return;
        }

        foreach (var group in levels.GroupBy(level => level.LevelId ?? string.Empty, StringComparer.Ordinal))
        {
            if (string.IsNullOrWhiteSpace(group.Key))
            {
                faults.Add(new CanonFault(CanonCodes.LevelEmpty, "(blank)"));
            }
            else if (group.Count() > 1)
            {
                faults.Add(new CanonFault(CanonCodes.LevelDuplicate, group.Key + " x" + group.Count()));
            }
        }

        var declared = new HashSet<string>(
            levels.Where(level => !string.IsNullOrWhiteSpace(level.LevelId)).Select(level => level.LevelId.Trim()),
            StringComparer.Ordinal);
        var roots = levels.Where(level => level.IsRoot).ToArray();
        if (roots.Length != 1)
        {
            faults.Add(new CanonFault(CanonCodes.LevelRootCount, roots.Length.ToString()));
        }

        foreach (var level in levels)
        {
            var id = level.LevelId ?? string.Empty;
            if (level.Order < 0) faults.Add(new CanonFault(CanonCodes.LevelOrderInvalid, id + ":" + level.Order));
            if (level.IsRoot)
            {
                if (!string.IsNullOrWhiteSpace(level.ContainsEdgeType))
                {
                    faults.Add(new CanonFault(CanonCodes.LevelRootEdge, id));
                }

                continue;
            }

            if (string.IsNullOrWhiteSpace(level.ContainsEdgeType))
            {
                faults.Add(new CanonFault(CanonCodes.LevelContainsEdgeUndeclared, id + ":(blank)"));
            }

            if (!declared.Contains(level.ParentLevelId!.Trim()))
            {
                faults.Add(new CanonFault(CanonCodes.LevelParentUndeclared, id + "->" + level.ParentLevelId));
                continue;
            }

            var seen = new HashSet<string>(StringComparer.Ordinal) { id };
            var cursor = level.ParentLevelId;
            while (!string.IsNullOrWhiteSpace(cursor))
            {
                if (!seen.Add(cursor.Trim()))
                {
                    faults.Add(new CanonFault(CanonCodes.LevelParentCycle, id + "->" + cursor));
                    break;
                }

                cursor = levels.FirstOrDefault(candidate =>
                    string.Equals(candidate.LevelId, cursor, StringComparison.Ordinal))?.ParentLevelId;
            }
        }

        foreach (var group in levels
                     .Where(level => !level.IsRoot)
                     .GroupBy(level => level.ParentLevelId ?? string.Empty, StringComparer.Ordinal))
        {
            foreach (var duplicate in group.GroupBy(level => level.Order).Where(item => item.Count() > 1))
            {
                faults.Add(new CanonFault(
                    CanonCodes.LevelOrderDuplicate,
                    group.Key + ":" + duplicate.Key + ":" + string.Join(",", duplicate.Select(level => level.LevelId))));
            }
        }
    }
}

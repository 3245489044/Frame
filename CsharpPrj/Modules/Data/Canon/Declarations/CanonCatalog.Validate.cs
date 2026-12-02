namespace Modules.Canon;

/// <summary>声明目录的分类/关系校验（与 <c>CanonCatalog.Build.cs</c> 同 partial）。</summary>
public sealed partial class CanonCatalog
{
    private static HashSet<string> ValidateEntityTypes(
        IReadOnlyList<EntityTypeDeclaration>? types,
        IReadOnlyList<LevelDeclaration> levels,
        List<CanonFault> faults)
    {
        var kinds = new HashSet<string>(StringComparer.Ordinal);
        if (types is null)
        {
            faults.Add(new CanonFault(CanonCodes.DeclarationUnavailable, "no-entity-types"));
            return kinds;
        }

        var levelsKnown = new HashSet<string>(
            levels.Select(level => level.LevelId).Where(id => !string.IsNullOrWhiteSpace(id)),
            StringComparer.Ordinal);

        foreach (var type in types)
        {
            if (string.IsNullOrWhiteSpace(type.Kind))
            {
                faults.Add(new CanonFault(CanonCodes.KindEmpty, "(blank)"));
                continue;
            }

            if (!type.IsWellFormed(out var reason))
            {
                faults.Add(new CanonFault(CanonCodes.KindFacetInvalid, type.Kind + ":" + reason));
            }

            if (!kinds.Add(type.Kind))
            {
                faults.Add(new CanonFault(CanonCodes.KindDuplicate, type.Kind));
            }

            if (!levelsKnown.Contains(type.LevelId ?? string.Empty))
            {
                faults.Add(new CanonFault(CanonCodes.KindLevelUndeclared, type.Kind + "->" + type.LevelId));
            }
        }

        foreach (var group in types
                     .Where(type => !string.IsNullOrWhiteSpace(type.Kind))
                     .GroupBy(type => type.LevelId ?? string.Empty, StringComparer.Ordinal))
        {
            foreach (var duplicate in group.GroupBy(type => type.Order).Where(item => item.Count() > 1))
            {
                faults.Add(new CanonFault(
                    CanonCodes.KindOrderDuplicate,
                    group.Key + ":" + duplicate.Key + ":" + string.Join(",", duplicate.Select(type => type.Kind))));
            }
        }

        return kinds;
    }

    private static void ValidateRelations(
        IReadOnlyList<RelationTypeDeclaration>? relations,
        HashSet<string> kinds,
        List<CanonFault> faults)
    {
        if (relations is null)
        {
            faults.Add(new CanonFault(CanonCodes.DeclarationUnavailable, "no-relations"));
            return;
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var relation in relations)
        {
            if (string.IsNullOrWhiteSpace(relation.Edge))
            {
                faults.Add(new CanonFault(CanonCodes.RelationEmpty, "(blank)"));
                continue;
            }

            if (!relation.IsWellFormed(out var facet))
            {
                var code = string.Equals(facet, "unique-cardinality", StringComparison.Ordinal)
                    ? CanonCodes.RelationUniqueCardinality
                    : CanonCodes.RelationPolicyInvalid;
                faults.Add(new CanonFault(code, relation.Edge + ":" + facet));
            }

            if (!seen.Add(relation.Edge))
            {
                faults.Add(new CanonFault(CanonCodes.RelationDuplicate, relation.Edge));
            }

            if (!string.IsNullOrWhiteSpace(relation.SrcKind) && !kinds.Contains(relation.SrcKind.Trim()))
            {
                faults.Add(new CanonFault(CanonCodes.RelationSrcUndeclared, relation.Edge + "->" + relation.SrcKind));
            }

            if (!string.IsNullOrWhiteSpace(relation.DstKind) && !kinds.Contains(relation.DstKind.Trim()))
            {
                faults.Add(new CanonFault(CanonCodes.RelationDstUndeclared, relation.Edge + "->" + relation.DstKind));
            }
        }
    }

    private static void ValidateLevelEdges(
        IReadOnlyList<LevelDeclaration> levels,
        IReadOnlyList<RelationTypeDeclaration> relations,
        List<CanonFault> faults)
    {
        var byEdge = new Dictionary<string, RelationTypeDeclaration>(StringComparer.Ordinal);
        foreach (var relation in relations)
        {
            if (!string.IsNullOrWhiteSpace(relation.Edge)) byEdge.TryAdd(relation.Edge, relation);
        }

        foreach (var level in levels)
        {
            if (level.IsRoot || string.IsNullOrWhiteSpace(level.ContainsEdgeType)) continue;
            if (!byEdge.TryGetValue(level.ContainsEdgeType.Trim(), out var relation))
            {
                faults.Add(new CanonFault(CanonCodes.LevelContainsEdgeUndeclared, level.LevelId + "->" + level.ContainsEdgeType));
                continue;
            }

            if (relation.Class != RelationClass.Containment)
            {
                faults.Add(new CanonFault(
                    CanonCodes.LevelContainsEdgeNotContainment,
                    level.LevelId + "->" + relation.Edge + ":" + RelationTypeDeclaration.NameOf(relation.Class)));
            }
        }
    }
}

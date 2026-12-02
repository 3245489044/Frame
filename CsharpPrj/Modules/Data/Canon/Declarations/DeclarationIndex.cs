namespace Modules.Canon;

/// <summary>声明位置（结构事实）：文件 + 行号；<see cref="Line"/> 0 = 未知（不参与跳转）。</summary>
public readonly record struct DeclarationSite(string File, int Line)
{
    /// <summary>是否可用（文件非空且行号已知）。</summary>
    public bool IsUsable => !string.IsNullOrWhiteSpace(File) && Line > 0;

    /// <inheritdoc />
    public override string ToString() => File + ":" + Line;
}

/// <summary>
/// 声明索引：分类 kind → 声明位置（可跳转的唯一定位面）。
/// <para>覆盖不足（任一声明分类无位置）⇒ 构建失败；禁产出半对索引，禁以「未见」冒充「不跳转」。</para>
/// </summary>
public sealed class DeclarationIndex
{
    private readonly Dictionary<string, DeclarationSite> _byKind;

    private DeclarationIndex(Dictionary<string, DeclarationSite> byKind) => _byKind = byKind;

    /// <summary>构建索引（声明分类全量覆盖；否则 <paramref name="index"/> 为 null）。</summary>
    public static bool TryBuild(
        CanonCatalog catalog,
        IReadOnlyDictionary<string, DeclarationSite>? sites,
        out DeclarationIndex? index,
        out IReadOnlyList<CanonFault> faults)
    {
        ArgumentNullException.ThrowIfNull(catalog);

        var issues = new List<CanonFault>();
        var built = new Dictionary<string, DeclarationSite>(StringComparer.Ordinal);
        if (sites is null)
        {
            issues.Add(new CanonFault(CanonCodes.DeclarationSiteMissing, "no-sites"));
        }
        else
        {
            foreach (var pair in sites)
            {
                if (!pair.Value.IsUsable)
                {
                    issues.Add(new CanonFault(CanonCodes.DeclarationSiteMissing, pair.Key));
                    continue;
                }

                if (!catalog.TryEntityType(pair.Key, out _))
                {
                    issues.Add(new CanonFault(CanonCodes.DeclarationSiteUndeclared, pair.Key));
                    continue;
                }

                if (!built.TryAdd(pair.Key, pair.Value))
                {
                    issues.Add(new CanonFault(CanonCodes.DeclarationSiteDuplicate, pair.Key));
                }
            }
        }

        foreach (var type in catalog.EntityTypes)
        {
            if (!built.ContainsKey(type.Kind))
            {
                issues.Add(new CanonFault(CanonCodes.DeclarationSiteMissing, type.Kind));
            }
        }

        if (issues.Count > 0)
        {
            index = null;
            faults = issues;
            return false;
        }

        index = new DeclarationIndex(built);
        faults = Array.Empty<CanonFault>();
        return true;
    }

    /// <summary>分类声明位置（未索引 ⇒ false）。</summary>
    public bool TrySite(string? kind, out DeclarationSite site)
    {
        site = default;
        if (string.IsNullOrWhiteSpace(kind)) return false;
        return _byKind.TryGetValue(kind.Trim(), out site);
    }

    /// <summary>已索引的分类数（= 声明分类数；用于覆盖正对照）。</summary>
    public int Count => _byKind.Count;
}

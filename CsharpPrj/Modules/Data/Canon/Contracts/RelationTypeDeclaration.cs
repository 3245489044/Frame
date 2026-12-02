namespace Modules.Canon;

/// <summary>关系类别（引用类型）：包含 / 引用 / 数据流 / 类型 / 调用。</summary>
public enum RelationClass
{
    /// <summary>归属/包含（父 → 子）。</summary>
    Containment = 0,

    /// <summary>一般引用。</summary>
    Reference = 1,

    /// <summary>数据流向（上游 → 下游）。</summary>
    DataFlow = 2,

    /// <summary>类型关系（实现/继承/声明类型）。</summary>
    Type = 3,

    /// <summary>控制流调用（供调用层次查询）。</summary>
    Call = 4,
}

/// <summary>关系基数：单值 / 多值。</summary>
public enum RelationCardinality
{
    /// <summary>至多一个目标。</summary>
    Single = 0,

    /// <summary>零到多个目标。</summary>
    Multiple = 1,
}

/// <summary>
/// 关系类型声明（引用契约的唯一来源）：边名 + 类别 + 端点 + 图策略。
/// <para><see cref="SrcKind"/> / <see cref="DstKind"/> 为 null 表示不约束端点类型（= 声明面的 <c>any</c>）。</para>
/// <para>未声明边名 ⇒ 禁止建边（R10 式拒绝）；未知类别 ⇒ 装配期失败。</para>
/// </summary>
public sealed record RelationTypeDeclaration(
    string Edge,
    RelationClass Class,
    string? SrcKind,
    string? DstKind,
    RelationCardinality Cardinality,
    string Identity,
    string Tombstone,
    bool Unique,
    string Revive,
    string Cascade,
    string Display,
    int Version = 1,
    int SchemaVersion = CanonSchema.CurrentDeclarationVersion)
{
    /// <summary>声明是否完整可判（策略字段齐全 + 单值必须唯一）。失败时 <paramref name="facet"/> = 问题 facet。</summary>
    public bool IsWellFormed(out string? facet)
    {
        facet = null;
        if (string.IsNullOrWhiteSpace(Edge))
        {
            facet = "edge";
            return false;
        }

        if (string.IsNullOrWhiteSpace(Identity)
            || string.IsNullOrWhiteSpace(Tombstone)
            || string.IsNullOrWhiteSpace(Revive)
            || string.IsNullOrWhiteSpace(Cascade)
            || string.IsNullOrWhiteSpace(Display))
        {
            facet = "policy";
            return false;
        }

        if (Cardinality == RelationCardinality.Single && !Unique)
        {
            facet = "unique-cardinality";
            return false;
        }

        if (Version <= 0 || SchemaVersion <= 0)
        {
            facet = "version";
            return false;
        }

        return true;
    }

    /// <summary>类别 → 声明面文本（唯一映射；生成与校验共用）。</summary>
    public static string NameOf(RelationClass value) => value switch
    {
        RelationClass.Containment => "Containment",
        RelationClass.Reference => "Reference",
        RelationClass.DataFlow => "DataFlow",
        RelationClass.Type => "Type",
        RelationClass.Call => "Call",
        _ => throw new ArgumentOutOfRangeException(nameof(value), value, "未声明的关系类别。"),
    };

    /// <summary>声明面文本 → 类别（大小写不敏感；未声明 ⇒ false，禁默认归类）。</summary>
    public static bool TryParseClass(string? text, out RelationClass value)
    {
        value = default;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var normalized = text.Trim();
        foreach (var candidate in Enum.GetValues<RelationClass>())
        {
            if (string.Equals(NameOf(candidate), normalized, StringComparison.OrdinalIgnoreCase))
            {
                value = candidate;
                return true;
            }
        }

        return false;
    }

    /// <summary>声明面文本 → 基数（<c>single</c>/<c>multiple</c>；未声明 ⇒ false）。</summary>
    public static bool TryParseCardinality(string? text, out RelationCardinality value)
    {
        value = default;
        if (string.IsNullOrWhiteSpace(text)) return false;
        if (string.Equals(text.Trim(), "single", StringComparison.OrdinalIgnoreCase))
        {
            value = RelationCardinality.Single;
            return true;
        }

        if (string.Equals(text.Trim(), "multiple", StringComparison.OrdinalIgnoreCase))
        {
            value = RelationCardinality.Multiple;
            return true;
        }

        return false;
    }
}

namespace Share.DataSlice.Audit;

/// <summary>合同要求种类（可枚举，禁「视情况而定」）。</summary>
public enum SliceRequirementKind
{
    NonEmptySegment = 0,
    AppendOnly = 1,
    ProjectionFollowsTruth = 2,
    CauseCoverage = 3,
    Integrity = 4,
}

/// <summary>合同要求：种类 + 可选阈值/表。未设阈值 = 种类默认判据。</summary>
public sealed record SliceRequirement(SliceRequirementKind Kind, double Threshold = 0, string? Table = null)
{
    public static SliceRequirement NonEmpty() => new(SliceRequirementKind.NonEmptySegment);
    public static SliceRequirement AppendOnly() => new(SliceRequirementKind.AppendOnly);
    public static SliceRequirement Projection() => new(SliceRequirementKind.ProjectionFollowsTruth);
    public static SliceRequirement Integrity() => new(SliceRequirementKind.Integrity);
}

/// <summary>合同禁止项：指定表出现任何变更即违规（如缓存表不得进入运行推进）。</summary>
public sealed record SliceForbid(string Table, SliceTableRole Role = SliceTableRole.Cache);

/// <summary>
/// 运行合同（判据宿主输入；阈值与口径由消费方声明）。
/// <para><see cref="EmptyExcuseSuffix"/> = 空段的豁免标记后缀；由消费方命名（框架不解释语义）。</para>
/// </summary>
public sealed record SliceContract(
    string Name,
    IReadOnlyList<SliceRequirement> Requirements,
    IReadOnlyList<SliceForbid> Forbids,
    bool AllowEmptySegment = false,
    string EmptyExcuseSuffix = ":no-progress",
    double MinCauseCoverage = 0.0,
    bool RequireIntegrity = true);

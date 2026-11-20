namespace Share.Frameworks.Operations;

/// <summary>
/// 操作声明（一个 kind 一行）：stages / 预算 / 停滞判据 / 能力面。
/// <para>声明面单源：<c>Config/execution/operation-profiles.json</c>；本类型只是装载结果。</para>
/// </summary>
public sealed record OperationProfile(
    string Kind,
    IReadOnlyList<string> Stages,
    TimeSpan? Deadline,
    StallPolicy Stall,
    IReadOnlyList<string> Capabilities,
    bool UsesExecutionLedger = false)
{
    public OperationKind AsKind() => new(Kind);
}

/// <summary>
/// 声明集合：按 kind 查表。未知 kind ⇒ 抛（声明面完整性错误，禁静默回落默认值）。
/// </summary>
public sealed class OperationProfileSet
{
    private readonly Dictionary<string, OperationProfile> _profiles;

    public OperationProfileSet(IEnumerable<OperationProfile> profiles)
    {
        ArgumentNullException.ThrowIfNull(profiles);

        _profiles = new Dictionary<string, OperationProfile>(StringComparer.Ordinal);
        foreach (var profile in profiles)
        {
            if (string.IsNullOrWhiteSpace(profile.Kind))
                throw new ArgumentException("profile 的 kind 不能为空。", nameof(profiles));
            if (!_profiles.TryAdd(profile.Kind, profile))
                throw new ArgumentException($"profile 重复声明同一 kind：{profile.Kind}。", nameof(profiles));
        }
    }

    public static OperationProfileSet Empty { get; } = new(Array.Empty<OperationProfile>());

    public int Count => _profiles.Count;

    public IReadOnlyList<OperationProfile> All
        => _profiles.Values.OrderBy(p => p.Kind, StringComparer.Ordinal).ToArray();

    public bool TryGet(OperationKind kind, out OperationProfile profile)
        => _profiles.TryGetValue(kind.Id, out profile!);

    public OperationProfile Required(OperationKind kind)
    {
        if (TryGet(kind, out var profile)) return profile;
        throw new UnknownOperationKindException(kind.Id);
    }
}

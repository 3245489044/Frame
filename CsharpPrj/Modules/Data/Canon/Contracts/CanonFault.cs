namespace Modules.Canon;

/// <summary>声明/索引故障（受控码 + 结构事实细节；禁只给一句叙述）。</summary>
/// <param name="Code">原因码（取 <see cref="CanonCodes"/>）。</param>
/// <param name="Detail">定位细节（层/分类/边名或 facet 名）。</param>
public sealed record CanonFault(string Code, string Detail)
{
    /// <inheritdoc />
    public override string ToString() => Code + ":" + Detail;
}

/// <summary>声明集不可用（装配级失败）：携带全部故障，禁只抛首错。</summary>
public sealed class CanonDeclarationException : Exception
{
    /// <summary>构造：故障集必须非空（空集 ⇒ 编程错误）。</summary>
    public CanonDeclarationException(IReadOnlyList<CanonFault> faults)
        : base(BuildMessage(faults))
        => Faults = faults;

    /// <summary>全部故障（按发现序）。</summary>
    public IReadOnlyList<CanonFault> Faults { get; }

    private static string BuildMessage(IReadOnlyList<CanonFault> faults)
    {
        ArgumentNullException.ThrowIfNull(faults);
        if (faults.Count == 0) throw new ArgumentException("故障集不可为空。", nameof(faults));
        return "声明集不可用：" + string.Join(" | ", faults);
    }
}

namespace Share.Frameworks.Operations;

/// <summary>
/// 长操作种类 —— <b>开放键</b>，不是枚举。
/// <para>取值由声明面（<c>Config/execution/operation-profiles.json</c>）枚举；新增一种操作 = 加一行 profile + 一个 Provider，
/// 不改 Host。本类型刻意不列举任何产品域种类（send/build/test…），否则通用层会持有领域词
/// （对齐 AX.DimensionalityReduction / ANTI-FRAME-DOMAIN-LEAK）。</para>
/// </summary>
public readonly record struct OperationKind
{
    public OperationKind(string id)
    {
        if (string.IsNullOrWhiteSpace(id))
            throw new ArgumentException("操作种类不能为空。", nameof(id));
        Id = id.Trim();
    }

    /// <summary>种类标识（profile 键、Provider 键、账本 kind 列共用同一字符串）。</summary>
    public string Id { get; }

    public override string ToString() => Id;
}

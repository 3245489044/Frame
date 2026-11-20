namespace Share.Frameworks.Operations;

/// <summary>装配档：Off = 不接管（只保留类）；Shadow = 记账不拒绝；Enforce = 按原因码拒绝。</summary>
public enum OperationsMode
{
    Off = 0,
    Shadow = 1,
    Enforce = 2,
}

/// <summary>停滞档：Observe = 只发 Stalled；Enforce = 连续超阈升级为可裁决失败。</summary>
public enum OperationsStallMode
{
    Observe = 0,
    Enforce = 1,
}

/// <summary>
/// 宿主侧的装配声明（数值单源在 profile；这里只放开关与落点）。
/// <para><b>默认 Off</b>：接线批次改声明为 Shadow → 实测基线 → Enforce（与 Baselines 的既有翻档方式一致）。</para>
/// </summary>
public sealed record OperationsOptions(
    OperationsMode Mode = OperationsMode.Off,
    OperationsStallMode Stall = OperationsStallMode.Observe,
    string? LedgerDirectory = null,
    string? Batch = null)
{
    /// <summary>是否接管（Off 时 Host 的提交入口拒绝，调用方必须显式判断）。</summary>
    public bool Enabled => Mode != OperationsMode.Off;

    /// <summary>
    /// 账本目录：显式声明 &gt; <c>WF_DATA_ROOT</c> &gt; 当前工作目录下的 <c>Data</c>；
    /// 末尾统一接 <c>Tests\operations</c>（与 project.md §1.3 的 testDataRoot 同源）。
    /// </summary>
    public string ResolveLedgerDirectory()
    {
        if (!string.IsNullOrWhiteSpace(LedgerDirectory))
            return LedgerDirectory!;

        var dataRoot = Environment.GetEnvironmentVariable("WF_DATA_ROOT");
        if (string.IsNullOrWhiteSpace(dataRoot))
            dataRoot = Path.Combine(Directory.GetCurrentDirectory(), "Data");

        return Path.Combine(dataRoot!, "Tests", "operations");
    }

    /// <summary>本次批标识（账本文件名）；缺省 <c>adhoc-yyyyMMdd</c>。</summary>
    public string ResolveBatch()
        => string.IsNullOrWhiteSpace(Batch)
            ? $"adhoc-{DateTimeOffset.Now:yyyyMMdd}"
            : Batch!.Trim();
}

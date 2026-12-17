namespace Modules.Frameworks.BaseContextKernel;

/// <summary>
/// 数据所有权目录项：每个数据集明确唯一写者、是否派生可重建、重建命令与保留策略。
/// <para>用于在框架层阻止“多写路径放大/第二真源/静默删数据”一类问题。</para>
/// </summary>
public sealed record DataOwnershipRecord
{
    public required string Dataset { get; init; }
    public required string Owner { get; init; }
    public required bool Derivable { get; init; }
    public string? RebuildCommand { get; init; }
    public string Retention { get; init; } = "keep";
    public string TruthClass { get; init; } = "fact";

    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(Dataset)) throw new ArgumentException("dataset-empty");
        if (string.IsNullOrWhiteSpace(Owner)) throw new ArgumentException("dataset-owner-empty:" + Dataset);
        if (string.IsNullOrWhiteSpace(Retention)) throw new ArgumentException("dataset-retention-empty:" + Dataset);
        if (string.IsNullOrWhiteSpace(TruthClass)) throw new ArgumentException("dataset-truth-class-empty:" + Dataset);
        if (Derivable && string.IsNullOrWhiteSpace(RebuildCommand))
        {
            throw new ArgumentException("dataset-derivable-requires-rebuild-command:" + Dataset);
        }
    }
}

/// <summary>数据所有权目录（纯内存登记；重复数据集或缺少重建命令的派生集直接 fail-fast）。</summary>
public sealed class DataOwnershipCatalog
{
    private readonly Dictionary<string, DataOwnershipRecord> _records = new(StringComparer.Ordinal);

    public DataOwnershipCatalog Register(DataOwnershipRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        record.Validate();
        if (!_records.TryAdd(record.Dataset, record))
        {
            throw new InvalidOperationException("dataset-duplicate:" + record.Dataset);
        }

        return this;
    }

    public bool TryGet(string dataset, out DataOwnershipRecord? record)
    {
        if (string.IsNullOrWhiteSpace(dataset))
        {
            record = null;
            return false;
        }

        return _records.TryGetValue(dataset, out record);
    }

    public IReadOnlyList<DataOwnershipRecord> All
        => _records.Values.OrderBy(r => r.Dataset, StringComparer.Ordinal).ToArray();

    public IReadOnlyList<DataOwnershipRecord> ValidateAll()
    {
        foreach (var record in _records.Values) record.Validate();
        return All;
    }
}

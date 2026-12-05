using System.Text.Json;
using DataCenter.Protocol.Dataflow;
using DataCenter.Protocol.Standards;
using Plate.JsonMethod.Utilities;

namespace DataCenter.Standards;

/// <summary>
/// 标准目录实现（设计文档 §3.2 <c>StandardCatalog</c>）：惰性、确定性排序（键 Ordinal 升序）、键唯一。
/// <para>
/// 四视图 = 端口 / 数据 / 事件 / 替身；原始文本随目录同行（供内核 <c>PortComposer.Seed</c> 播种——
/// 内核只吃文本，不读文件）。
/// </para>
/// </summary>
public sealed class StandardCatalog : IStandardCatalog
{
    private readonly Dictionary<string, PortStandard> _ports;
    private readonly Dictionary<string, DataStandardItem> _data;
    private readonly Dictionary<string, EventStandard> _events;
    private readonly Dictionary<string, FakeStandard> _fakes;
    private readonly Dictionary<string, DataProductSpec> _products;

    private StandardCatalog(
        IReadOnlyList<PortStandard> ports,
        IReadOnlyList<DataStandardItem> data,
        IReadOnlyList<EventStandard> events,
        IReadOnlyList<FakeStandard> fakes,
        IReadOnlyList<DataProductSpec> products,
        string portsJson,
        string? eventsJson,
        string? fakesJson,
        string? productsJson)
    {
        Ports = ports;
        Data = data;
        Events = events;
        Fakes = fakes;
        Products = products;
        PortsJson = portsJson;
        EventsJson = eventsJson;
        FakesJson = fakesJson;
        ProductsJson = productsJson;
        _ports = IndexUnique("ports", ports, p => p.Key);
        _data = IndexUnique("data", data, d => d.Key);
        _events = IndexUnique("events", events, e => e.Key);
        _fakes = IndexUnique("fakes", fakes, f => f.PortKey);
        _products = IndexUnique("products", products, p => p.ProductId);
    }

    public IReadOnlyList<PortStandard> Ports { get; }

    public IReadOnlyList<DataStandardItem> Data { get; }

    public IReadOnlyList<EventStandard> Events { get; }

    public IReadOnlyList<FakeStandard> Fakes { get; }

    public string PortsJson { get; }

    public string? EventsJson { get; }

    /// <summary>替身台账原始 JSON（可为 null = 无仓库级默认替身）。</summary>
    public string? FakesJson { get; }

    /// <summary>数据产品标准（第五本台账；产品键 Ordinal 升序）。</summary>
    public IReadOnlyList<DataProductSpec> Products { get; }

    /// <summary>产品台账原始 JSON（可为 null = 未提供产品台账）。</summary>
    public string? ProductsJson { get; }

    /// <summary>端口键集合（Ordinal 升序）。</summary>
    public IReadOnlyList<string> PortKeys => Ports.Select(p => p.Key).ToArray();

    /// <summary>数据键集合（Ordinal 升序；C3/C4 的取值域）。</summary>
    public IReadOnlyList<string> DataKeys => Data.Select(d => d.Key).ToArray();

    /// <summary>事件键集合（Ordinal 升序；C2 的取值域）。</summary>
    public IReadOnlyList<string> EventKeys => Events.Select(e => e.Key).ToArray();

    /// <summary>建唯一索引；重复键在索引构造前转成统一异常（保留 C1 文案，不让 BCL ArgumentException 抢先）。</summary>
    private static Dictionary<string, T> IndexUnique<T>(
        string section, IReadOnlyList<T> items, Func<T, string> keySelector)
    {
        var duplicates = items.Select(keySelector)
            .GroupBy(key => key, StringComparer.Ordinal)
            .Where(group => group.Count() > 1)
            .Select(group => group.Key)
            .ToArray();
        if (duplicates.Length > 0)
        {
            var detail = duplicates.Select(key => $"C1 键不唯一：{section} 段重复键 '{key}'").ToArray();
            throw new StandardViolationException(
                $"标准装载校验失败（{detail.Length} 条）：{Environment.NewLine}  "
                + string.Join(Environment.NewLine + "  ", detail),
                detail);
        }

        return items.ToDictionary(keySelector, StringComparer.Ordinal);
    }

    /// <summary>装载三本台账（<paramref name="portsJson"/> 必给：含 ports/data 两段）。</summary>
    public static StandardCatalog Load(
        string portsJson,
        string? eventsJson = null,
        string? fakesJson = null,
        string? productsJson = null)
        => LoadPortsAndData(portsJson, eventsJson, fakesJson, productsJson);

    private static StandardCatalog LoadPortsAndData(
        string portsJson, string? eventsJson, string? fakesJson, string? productsJson)
    {
        // 同一根文档只解析一次：ports/data 共用 JsonDocument（DC-R08 的 Standards 部分）。
        using var document = JsonDocument.Parse(portsJson, JsonTolerantReader.Tolerant);
        var root = document.RootElement.Clone(); // 模型保留 JsonElement 载荷；克隆一次使文档可立即释放。
        var ports = StandardJson.ReadPorts(root);
        var data = StandardJson.ReadData(root);
        return new StandardCatalog(
            ports,
            data,
            eventsJson is null ? [] : StandardJson.ReadEvents(eventsJson),
            fakesJson is null ? [] : StandardJson.ReadFakes(fakesJson),
            productsJson is null ? [] : StandardJson.ReadProducts(productsJson),
            portsJson,
            eventsJson,
            fakesJson,
            productsJson);
    }

    /// <summary>装载并校验（结构门 + 语义判据；失败即抛 <see cref="StandardViolationException"/>，阻塞装载）。</summary>
    /// <param name="validateSchema">是否先跑结构门（默认 true）；置 false 可单独回退结构校验。</param>
    public static StandardCatalog LoadValidated(
        string portsJson,
        string? eventsJson = null,
        string? fakesJson = null,
        StandardConsistencyOptions? options = null,
        bool validateSchema = true,
        string? productsJson = null)
    {
        var schemaViolations = validateSchema ? CollectSchemaViolations(portsJson, eventsJson, fakesJson, productsJson) : [];

        var catalog = Load(portsJson, eventsJson, fakesJson, productsJson);
        if (schemaViolations.Count == 0)
        {
            // 结构门全绿 → 走语义判据单一路径（文案与异常与迁移前逐字一致）
            StandardConsistency.EnsureValid(catalog, options);
            return catalog;
        }

        // 结构与语义一次报全（避免「先修结构再发现语义违规」的往返）
        var violations = new List<string>(schemaViolations);
        violations.AddRange(StandardConsistency.Check(catalog, options));

        throw new StandardViolationException(
            $"标准装载校验失败（先结构后语义；{violations.Count} 条）：" +
            Environment.NewLine + "  " + string.Join(Environment.NewLine + "  ", violations),
            violations);
    }

    /// <summary>结构门违规收集（五本台账各按其内嵌 schema；无文本的台账跳过）。</summary>
    private static List<string> CollectSchemaViolations(
        string portsJson,
        string? eventsJson,
        string? fakesJson,
        string? productsJson)
    {
        var violations = new List<string>();
        violations.AddRange(StandardSchemaValidator.Validate(portsJson, StandardSchemas.Ports, "ports.json"));
        if (eventsJson is not null)
            violations.AddRange(StandardSchemaValidator.Validate(eventsJson, StandardSchemas.Events, "events.json"));
        if (fakesJson is not null)
            violations.AddRange(StandardSchemaValidator.Validate(fakesJson, StandardSchemas.Fakes, "fakes.json"));
        if (productsJson is not null)
            violations.AddRange(StandardSchemaValidator.Validate(productsJson, StandardSchemas.Products, "products.json"));

        return violations;
    }

    /// <summary>取端口标准（未登记 → null）。</summary>
    public PortStandard? FindPort(string key) => _ports.GetValueOrDefault(key);

    /// <summary>取数据标准（未登记 → null）。</summary>
    public DataStandardItem? FindData(string key) => _data.GetValueOrDefault(key);

    /// <summary>取事件标准（未登记 → null）。</summary>
    public EventStandard? FindEvent(string key) => _events.GetValueOrDefault(key);

    /// <summary>取替身标准（未登记 → null）。</summary>
    public FakeStandard? FindFake(string portKey) => _fakes.GetValueOrDefault(portKey);

    /// <summary>取数据产品标准（未登记 → null）。</summary>
    public DataProductSpec? FindProduct(string productId) => _products.GetValueOrDefault(productId);
}

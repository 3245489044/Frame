namespace Operation.DataStoreDriven.Abstractions;

/// <summary>
/// 单表中性描述（声明面 <c>[Table]</c> + <c>[NameSpace]</c> 的投影结果）。
/// <para>职责边界：本类型只回答「表是什么、物理名怎么来、是否进切面账」；
/// 建表执行仍归既有 <see cref="ITableCatalog"/>（DDL 清单），两者**不得合并**
/// （同名不同义会制造第二真值）。</para>
/// </summary>
/// <param name="LogicalName">逻辑表名（<c>[Table]</c> 名）。</param>
/// <param name="Container">容器名（物理名主体）。</param>
/// <param name="NamespaceId">归属族 id（<c>ns=</c>；空 = 未归属）。</param>
/// <param name="Prefix">族前缀（来自 <c>[NameSpace]</c>；空 = 不加前缀）。</param>
/// <param name="KeyColumn">键列（<c>key=</c>）。</param>
/// <param name="ContentColumn">内容列（列标志 <c>source</c>；无 ⇒ null，禁假装可做行内容快照）。</param>
/// <param name="Capture">采集策略受控词（<c>full|probe|off</c>；空 = 未声明，由 <see cref="DataTableCatalog.Validate"/> 判红）。</param>
/// <param name="Kind">声明形态（<c>kind=</c>；<c>litedb</c> = 非 SQLite 集合）。</param>
public sealed record DataTableDescriptor(
    string LogicalName,
    string Container,
    string NamespaceId,
    string Prefix,
    string KeyColumn,
    string? ContentColumn,
    string Capture,
    string? Kind = null)
{
    /// <summary>物理表名（族前缀 + 容器名；前缀为空 ⇒ 原样）。</summary>
    public string PhysicalName => Prefix + Container;

    /// <summary>是否使用族前缀。</summary>
    public bool RequiresTablePrefix => Prefix.Length > 0;
}

/// <summary>族声明（<c>[NameSpace]</c>）；<paramref name="Prefix"/> 空 = 不加前缀。</summary>
public sealed record DataTableNamespace(string Id, string Prefix);

/// <summary>
/// 表声明目录：**唯一**回答「族 / 前缀 / 物理名 / 键列 / 内容列 / 采集策略」的读面。
/// <para>未命中 ⇒ null（禁猜测前缀或按名称约定推导）。</para>
/// </summary>
public interface IDataTableCatalog
{
    /// <summary>全部已声明表（声明序）。</summary>
    IReadOnlyCollection<DataTableDescriptor> Tables { get; }

    /// <summary>族声明（原始声明序；重复族 id 由 <see cref="Validate"/> 判红）。</summary>
    IReadOnlyCollection<DataTableNamespace> Namespaces { get; }

    /// <summary>按物理表名查（捕获钩子看到的是物理名）。</summary>
    DataTableDescriptor? FindByPhysicalName(string physicalName);

    /// <summary>按逻辑表名查。</summary>
    DataTableDescriptor? FindByLogicalName(string logicalName);

    /// <summary>
    /// 启动前自检子集（表级：族归属 / 前缀一致 / capture 非空）。
    /// <para>声明面全量判据（含重复族 id / 非法前缀 / capture 受控词 / full 无 source 列）以门禁
    /// <c>TableWriteDeclaration</c> 为权威；本方法只覆盖「进入运行期前的投影自洽」。</para>
    /// </summary>
    IReadOnlyList<string> Validate();
}

/// <summary>表声明目录默认实现（逻辑名 + 物理名双索引；族声明随目录同源保存）。</summary>
public sealed class DataTableCatalog : IDataTableCatalog
{
    private readonly Dictionary<string, DataTableDescriptor> _byLogical;
    private readonly Dictionary<string, DataTableDescriptor> _byPhysical;

    /// <summary>由描述集构造（重复键取首条；残留由门禁「族前缀唯一」判据暴露）。</summary>
    public DataTableCatalog(IEnumerable<DataTableDescriptor> tables)
        : this(tables, Array.Empty<DataTableNamespace>())
    {
    }

    /// <summary>由描述集 + 族声明构造（族映射只在此投影一次）。</summary>
    public DataTableCatalog(IEnumerable<DataTableDescriptor> tables, IEnumerable<DataTableNamespace> namespaces)
    {
        ArgumentNullException.ThrowIfNull(tables);
        ArgumentNullException.ThrowIfNull(namespaces);

        var list = new List<DataTableDescriptor>();
        _byLogical = new Dictionary<string, DataTableDescriptor>(StringComparer.OrdinalIgnoreCase);
        _byPhysical = new Dictionary<string, DataTableDescriptor>(StringComparer.OrdinalIgnoreCase);
        foreach (var table in tables)
        {
            if (table is null || string.IsNullOrWhiteSpace(table.LogicalName)) continue;
            list.Add(table);
            _byLogical.TryAdd(table.LogicalName, table);
            _byPhysical.TryAdd(table.PhysicalName, table);
        }

        Tables = list;
        Namespaces = new List<DataTableNamespace>(namespaces);
    }

    /// <summary>空目录（声明缺失时使用；不得作为生产默认）。</summary>
    public static DataTableCatalog Empty { get; } =
        new(Array.Empty<DataTableDescriptor>(), Array.Empty<DataTableNamespace>());

    /// <inheritdoc />
    public IReadOnlyCollection<DataTableDescriptor> Tables { get; }

    /// <inheritdoc />
    public IReadOnlyCollection<DataTableNamespace> Namespaces { get; }

    /// <inheritdoc />
    public DataTableDescriptor? FindByPhysicalName(string physicalName)
        => !string.IsNullOrWhiteSpace(physicalName) && _byPhysical.TryGetValue(physicalName, out var table)
            ? table
            : null;

    /// <inheritdoc />
    public DataTableDescriptor? FindByLogicalName(string logicalName)
        => !string.IsNullOrWhiteSpace(logicalName) && _byLogical.TryGetValue(logicalName, out var table)
            ? table
            : null;

    /// <inheritdoc />
    public IReadOnlyList<string> Validate()
    {
        var violations = new List<string>();
        var prefixes = new HashSet<string>(StringComparer.Ordinal);
        var idToPrefix = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var ns in Namespaces)
        {
            if (string.IsNullOrWhiteSpace(ns.Id))
            {
                violations.Add("namespace-id-empty");
                continue;
            }

            if (idToPrefix.ContainsKey(ns.Id))
            {
                violations.Add("namespace-id-duplicate:" + ns.Id);
            }
            else
            {
                idToPrefix[ns.Id] = ns.Prefix ?? string.Empty;
            }

            var prefix = ns.Prefix ?? string.Empty;
            if (prefix.Length > 0 && !prefixes.Add(prefix))
            {
                violations.Add("namespace-prefix-duplicate:" + prefix);
            }

            foreach (var ch in prefix)
            {
                if (char.IsLetterOrDigit(ch) || ch == '_') continue;
                violations.Add("namespace-prefix-illegal:" + ns.Id);
                break;
            }
        }

        foreach (var table in Tables)
        {
            if (string.IsNullOrWhiteSpace(table.NamespaceId))
            {
                violations.Add("table-namespace-missing:" + table.LogicalName);
                continue;
            }

            if (!idToPrefix.TryGetValue(table.NamespaceId, out var prefix))
            {
                violations.Add("table-namespace-undeclared:" + table.LogicalName + "->" + table.NamespaceId);
                continue;
            }

            if (!string.Equals(prefix, table.Prefix ?? string.Empty, StringComparison.Ordinal))
            {
                violations.Add("table-namespace-prefix-mismatch:" + table.LogicalName);
            }

            if (string.IsNullOrWhiteSpace(table.Capture))
            {
                violations.Add("table-capture-missing:" + table.LogicalName);
            }
        }

        return violations;
    }
}

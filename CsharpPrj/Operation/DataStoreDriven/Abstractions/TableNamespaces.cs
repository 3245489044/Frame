namespace Operation.DataStoreDriven.Abstractions;

/// <summary>
/// 表命名空间（族级前缀）—— **物理表名的唯一派生点**。
/// <para>
/// 问题：<c>tables.ushar</c> 的 <c>container</c> 是逻辑名，物理名按族带前缀（core ⇒ <c>ur_</c>）；
/// 各装配点曾各自维护「哪些表带前缀」的手写名单（如 <c>prefixedCoreTables</c>），两份名单必然漂移。
/// </para>
/// <para>
/// 形态：命名空间把前缀声明一次，表只归属到族；未登记族 ⇒ 容器名原样（禁猜前缀）。
/// </para>
/// <para>
/// 迁移方向：本表是 <c>[NameSpace]</c> 声明解析落地前的**单点种子**；声明解析落地后改由 Usharp 编译结果投影，
/// 本类型对外签名（<see cref="NamespaceOf"/> / <see cref="ResolvePhysical(string)"/>）不变。
/// </para>
/// </summary>
public static class TableNamespaces
{
    /// <summary>业务核心族（物理名带 <c>ur_</c>）。</summary>
    public const string Core = "core";

    /// <summary>UI 声明/状态族（无前缀）。</summary>
    public const string Ui = "ui";

    /// <summary>运行结果/命令族（无前缀）。</summary>
    public const string Operation = "operation";

    /// <summary>族声明（id → 前缀；空前缀 = 不加前缀）。</summary>
    /// <param name="Id">族标识（受控词，见 <see cref="Core"/>/<see cref="Ui"/>/<see cref="Operation"/>）。</param>
    /// <param name="Prefix">物理名前缀（唯一；空 = 原样）。</param>
    public sealed record Namespace(string Id, string Prefix)
    {
        /// <summary>逻辑名 → 物理名（本族规则）。</summary>
        public string Apply(string container) => Prefix + container;
    }

    /// <summary>全部族声明（唯一一份前缀真源）。</summary>
    public static IReadOnlyList<Namespace> All { get; } = new[]
    {
        new Namespace(Core, "ur_"),
        new Namespace(Ui, string.Empty),
        new Namespace(Operation, string.Empty),
    };

    /// <summary>core 族成员（逻辑名）：唯一一份「哪些表带核心前缀」的声明。</summary>
    public static IReadOnlyCollection<string> CoreTables { get; } =
        new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "tasks",
            "nodes",
            "histories",
            "sessions",
            "session_logs",
            "outputs",
            "agent_coordination",
        };

    /// <summary>逻辑名 → 族（未登记 ⇒ null；调用方按无前缀派生）。</summary>
    public static string? NamespaceOf(string? logicalName)
    {
        if (string.IsNullOrWhiteSpace(logicalName)) return null;
        return CoreTables.Contains(logicalName.Trim()) ? Core : null;
    }

    /// <summary>族 id → 声明（未声明 ⇒ false；禁把「未声明」当成空前缀）。</summary>
    public static bool TryGet(string? id, out Namespace ns)
    {
        ns = null!;
        if (string.IsNullOrWhiteSpace(id)) return false;
        foreach (var candidate in All)
        {
            if (!string.Equals(candidate.Id, id.Trim(), StringComparison.OrdinalIgnoreCase)) continue;
            ns = candidate;
            return true;
        }

        return false;
    }

    /// <summary>按族派生物理名；族未声明 ⇒ 抛（禁按猜测前缀派生）。</summary>
    public static string ResolvePhysical(string container, string? namespaceId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(container);
        if (string.IsNullOrWhiteSpace(namespaceId)) return container.Trim();
        if (!TryGet(namespaceId, out var ns))
        {
            throw new InvalidOperationException(
                $"表命名空间未声明：'{namespaceId}'（物理名必须由族声明派生，禁猜测前缀）。");
        }

        return ns.Apply(container.Trim());
    }

    /// <summary>按表自身归属派生物理名（未登记族 ⇒ 容器名原样）。</summary>
    public static string ResolvePhysical(string container)
        => NamespaceOf(container) is { } id ? ResolvePhysical(container, id) : container.Trim();

    /// <summary>
    /// 声明自检（门禁/启动期可复算）：族 id 非空且不重复、非空前缀不重复、前缀字符合法。
    /// 返回违规清单（空 = 通过）。
    /// </summary>
    public static IReadOnlyList<string> Validate()
    {
        var violations = new List<string>();
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var prefixes = new HashSet<string>(StringComparer.Ordinal);
        foreach (var ns in All)
        {
            if (string.IsNullOrWhiteSpace(ns.Id))
            {
                violations.Add("namespace-id-empty");
            }
            else if (!ids.Add(ns.Id))
            {
                violations.Add("namespace-id-duplicate:" + ns.Id);
            }

            if (ns.Prefix.Length > 0 && !prefixes.Add(ns.Prefix))
            {
                violations.Add("namespace-prefix-duplicate:" + ns.Prefix);
            }

            foreach (var ch in ns.Prefix)
            {
                if (char.IsLetterOrDigit(ch) || ch == '_') continue;
                violations.Add("namespace-prefix-illegal:" + ns.Id);
                break;
            }
        }

        return violations;
    }
}

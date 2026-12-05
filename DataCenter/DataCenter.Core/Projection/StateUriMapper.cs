using DataCenter.Abstractions.Cells;
using DataCenter.Protocol.Projection;
using DataCenter.Protocol.Registry;

namespace Operation.StateBlock.Projection;

/// <summary>
/// 全键 ↔ 图 URI 的<b>唯一映射点</b>（DF7/R4：禁止各域自行拼接 URI 或手工剥离前缀）。
/// <list type="bullet">
/// <item>分层全键（写者/存储用）：<c>{namespace}:{scope}:{key}</c>，如 <c>{domain}.Session:taskA:sample.key</c></item>
/// <item>图 URI（导出/跨语言用）：<c>csg://{domain}/{tier}/{scope}/{key}</c>，如 <c>csg://{domain}/session/taskA/sample.key</c></item>
/// </list>
/// 展开规则：namespace 的 <c>.{Tier}</c> 后缀（由 <c>StateLayerScheme.ForDomain</c> 生成）拆为 URI 的 domain 与 tier 两段。
/// 域命名空间取值由接入方决定（本层不含任何具体域常量）。
/// </summary>
public static class StateUriMapper
{
    /// <summary>URI 方案名（对齐 CSG CanonicalForm.UriScheme）。</summary>
    public const string UriScheme = "csg";

    /// <summary>合成 scope 节点键（承载"分区归属"结构边的锚点；nodeKind = state.scope）。</summary>
    public const string ScopeNodeKey = "__scope";

    /// <summary>
    /// scope 子单元中不含三段式前缀的裸键所使用的通用命名空间。物理 scope 由子单元名提供；
    /// 该常量只让裸键获得确定的图坐标，不改变任何根全键或已有完整键的解释。
    /// </summary>
    public const string ScopeBareKeyNamespace = "scope";

    /// <summary>保留键转义前缀（<c>__</c> → <c>%5F%5F</c>）。</summary>
    private const string ReservedKeyEscape = "%5F%5F";

    /// <summary>
    /// 值节点 URI 的键段（F-41 保留键隔离）—— 真实状态键与 scope 锚点保留键（<see cref="ScopeNodeKey"/>）撞名时，
    /// 对值节点做百分号转义，使「锚点」与「同名状态值」落在不同节点 ID；否则锚点先占 ID，值节点被静默丢弃。
    /// 对所有字面 <c>%</c> 统一编码为 <c>%25</c>，避免 <c>__scope</c>、<c>%5F%5Fscope</c>
    /// 与 <c>%255F%255Fscope</c> 等键在同一 URI 键段上碰撞。不含 <c>%</c> 的普通键 URI 形态不变；
    /// 这不是完整 URL 编解码，也不改变四段式 URI 协议。
    /// </summary>
    public static string ValueKeySegment(string key)
    {
        if (string.Equals(key, ScopeNodeKey, StringComparison.Ordinal))
            return ReservedKeyEscape + key[2..];

        return key.Contains('%') ? key.Replace("%", "%25", StringComparison.Ordinal) : key;
    }

    private const string UriPrefix = "csg://";

    /// <summary>分层标识的线上表示（URI 段/注册键）；默认集 config/session/transient 仅为示例。</summary>
    public static string TierId(DataTier tier) => tier switch
    {
        DataTier.Config => "config",
        DataTier.Session => "session",
        DataTier.Transient => "transient",
        _ => throw new ArgumentOutOfRangeException(nameof(tier), tier, $"不支持的分层标识: {tier}"),
    };

    /// <summary>解析状态条目为图坐标（domain / tier / scope / key + 节点 URI）。</summary>
    /// <param name="entry">状态条目。</param>
    /// <param name="registry">
    /// 注册表（可选）：提供域别名表时，命名空间先经别名归并到逻辑域（一个逻辑域的多个命名空间 → 同一 domain，
    /// 使跨命名空间因果链闭合）；未提供则按 <c>.{Tier}</c> 后缀约定拆域。
    /// </param>
    public static StateUriRef Resolve(StateEntry entry, IStateRegistry? registry = null)
    {
        var domain = DomainOf(entry.Namespace, entry.Tier, registry);
        var tierId = TierId(entry.Tier);
        var uri = $"{UriPrefix}{domain}/{tierId}/{entry.Scope}/{ValueKeySegment(entry.Key)}";
        return new StateUriRef(domain, tierId, entry.Scope, entry.Key, entry.Namespace, uri);
    }

    /// <summary>由状态条目直接取节点 URI（<see cref="Resolve"/> 的便捷形态）。</summary>
    public static string ToUri(StateEntry entry) => Resolve(entry).Uri;

    /// <summary>分区（scope）锚点节点 URI —— 结构边 <c>structure.owns</c> 的源端。</summary>
    public static string ScopeNodeUri(StateUriRef reference)
        => $"{UriPrefix}{reference.Domain}/{reference.TierId}/{reference.Scope}/{ScopeNodeKey}";

    /// <summary>拆解分层全键（<c>{namespace}:{scope}:{key}</c>）；不符合分层形态（如对象 KV 前缀键）返回 false。</summary>
    public static bool TrySplitFullKey(string fullKey, out string ns, out string scope, out string key)
    {
        ns = scope = key = string.Empty;
        if (string.IsNullOrWhiteSpace(fullKey)) return false;

        var first = fullKey.IndexOf(':');
        if (first <= 0) return false;

        var second = fullKey.IndexOf(':', first + 1);
        if (second <= first + 1) return false;

        ns = fullKey[..first];
        scope = fullKey[(first + 1)..second];
        key = fullKey[(second + 1)..];
        return key.Length > 0;
    }

    /// <summary>解析图 URI 为四段（domain/tier/scope/key）；key 允许含 '/'（取剩余全部）。</summary>
    public static bool TryParseUri(string uri, out StateUriParts parts)
    {
        parts = default;
        if (string.IsNullOrWhiteSpace(uri) || !uri.StartsWith(UriPrefix, StringComparison.OrdinalIgnoreCase))
            return false;

        var segments = uri[UriPrefix.Length..].Split('/');
        if (segments.Length < 4) return false;

        var key = string.Join('/', segments[3..]);
        if (segments[0].Length == 0 || segments[1].Length == 0 || segments[2].Length == 0 || key.Length == 0)
            return false;

        parts = new StateUriParts(segments[0], segments[1], segments[2], DecodeKeySegment(key));
        return true;
    }

    /// <summary>
    /// <see cref="ValueKeySegment"/> 的逆变换，单遍识别 <c>%25</c> 与 <c>%5F%5F</c>。
    /// 单遍可保证 <c>%255F%255F</c> 只还原成字面 <c>%5F%5F</c>，不会二次变成 <c>__</c>；
    /// 其他百分号序列原样保留。锚点使用未转义的 <c>__scope</c>，解码后仍是 <c>__scope</c>。
    /// </summary>
    private static string DecodeKeySegment(string value)
    {
        if (value.IndexOf('%') < 0)
            return value;

        var builder = new System.Text.StringBuilder(value.Length);
        for (var i = 0; i < value.Length;)
        {
            if (i + 3 <= value.Length && value.AsSpan(i, 3).SequenceEqual("%25"))
            {
                builder.Append('%');
                i += 3;
            }
            else if (i == 0 && i + 6 <= value.Length && value.AsSpan(i, 6).SequenceEqual("%5F%5F"))
            {
                builder.Append("__");
                i += 6;
            }
            else
            {
                builder.Append(value[i]);
                i++;
            }
        }

        return builder.ToString();
    }

    private static string DomainOf(string ns, DataTier tier, IStateRegistry? registry = null)
    {
        // 域别名优先（装配期登记；机制通用，不含具体域名）：一个逻辑域的多个命名空间 → 同一 domain
        if (registry is not null && registry.TryResolveDomainAlias(ns, out var alias) && alias.Length > 0)
            return alias;

        var suffix = "." + tier.ToString();
        return ns.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)
            ? ns[..^suffix.Length]
            : ns;
    }
}

/// <summary>图坐标（domain/tier/scope/key + 节点 URI + 来源命名空间）。</summary>
public readonly record struct StateUriRef(
    string Domain,
    string TierId,
    string Scope,
    string Key,
    string Namespace,
    string Uri);

/// <summary>图 URI 的四段解析结果。</summary>
public readonly record struct StateUriParts(string Domain, string Tier, string Scope, string Key);

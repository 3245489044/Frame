using System.Text.Json.Serialization;

namespace TConfig;

/// <summary>
/// treeview 静态树节点声明（构造期静态数据，消费方：<c>ControlStaticDataApplier.ApplyTreeView</c>）。
/// 支持任意深度嵌套；懒加载节点用 <see cref="Lazy"/>=true 表达「有子节点但未加载」，
/// 运行时插入占位子节点显示 + 号，由 beforeexpand 命令加载真实子节点后以 patch 写回替换。
/// 与运行时 <c>TreeData</c>（命令返回值）共用同一套字段语义，二者以 JSON 字符串协议互通。
/// </summary>
public sealed class TreeNodeConfig
{
    /// <summary>节点唯一标识：写入 TreeNode.Tag，作为选中回读值与懒加载 provider 的 key（如文件夹路径）。</summary>
    [JsonPropertyName("id")]
    public string? Id { get; set; }

    /// <summary>显示文本（缺省 = Id）。</summary>
    [JsonPropertyName("text")]
    public string? Text { get; set; }

    /// <summary>子节点声明（任意深度递归）。</summary>
    [JsonPropertyName("children")]
    public List<TreeNodeConfig>? Children { get; set; }

    /// <summary>懒加载标记：true = 有子节点但未加载，插入占位节点显示 + 号，展开时由命令加载。</summary>
    [JsonPropertyName("lazy")]
    public bool Lazy { get; set; }

    /// <summary>显式声明「有子节点」（即使 Children 为空）；与 Lazy 一起用于强制显示 + 号。</summary>
    [JsonPropertyName("hasChildren")]
    public bool HasChildren { get; set; }

    /// <summary>图标名（ImageList key，可选；控件未配 ImageList 时忽略）。</summary>
    [JsonPropertyName("icon")]
    public string? Icon { get; set; }

    /// <summary>初始是否展开。</summary>
    [JsonPropertyName("expanded")]
    public bool Expanded { get; set; }
}

/// <summary>treeview 节点共享标记（构造期 applier 与运行期值契约共用，避免两处硬编码漂移）。</summary>
public static class TreeViewNodeMarkers
{
    /// <summary>占位节点的 Tag（含不可见前缀，避免与真实节点 id 冲突）。</summary>
    public const string PlaceholderTag = "\u0000__tree_lazy_placeholder__";

    /// <summary>占位节点显示文本。</summary>
    public const string PlaceholderText = "…";
}

/// <summary>
/// 结构化树写回协议（命令侧 TreeData 序列化 ↔ 值契约侧解析的单一真源）。
/// 前缀用不可见字符，避免与用户普通文本冲突；值契约检测到前缀走结构化解析，否则回落旧 folder/file 协议。
/// </summary>
public static class TreeProtocol
{
    public const string Prefix = "\u0000TREE1:";

    public static bool IsProtocol(string? text)
        => text != null && text.StartsWith(Prefix, StringComparison.Ordinal);

    public static string? GetJson(string? text)
        => IsProtocol(text) ? text![Prefix.Length..] : null;
}

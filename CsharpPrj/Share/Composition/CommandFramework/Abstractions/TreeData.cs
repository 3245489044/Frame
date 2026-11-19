using System.Text.Json;
using FrameworkAbstractions.Controls;

namespace CommandFramework.Abstractions;

/// <summary>
/// 结构化树数据：命令返回值，可穿过「ToString → 字符串写回 → 值契约」管线被 treeview 还原为任意深度节点。
/// <para>协议：以不可见前缀 <see cref="ProtocolPrefix"/> 标记，后接 JSON。值契约层（WinFormsValueContract）
/// 检测前缀走结构化解析；无前缀则回落旧 folder/file 文本协议——零回归。</para>
/// <para>两种模式：<c>full</c>（整树替换，保留展开态）/ <c>patch</c>（按 parentId 仅替换某节点子节点，懒加载用，
/// 不闪屏不丢展开态）。</para>
/// </summary>
public sealed class TreeData : IControlValue
{
    /// <summary>协议前缀（不可见字符，避免与用户文本冲突；单一真源在 TConfig.TreeProtocol）。</summary>
    public const string ProtocolPrefix = TConfig.TreeProtocol.Prefix;

    public string Mode { get; }
    public string? ParentId { get; }
    public IReadOnlyList<TreeNodeData> Nodes { get; }

    public TreeData(IEnumerable<TreeNodeData>? nodes, string mode = "full", string? parentId = null)
    {
        Mode = string.IsNullOrWhiteSpace(mode) ? "full" : mode.Trim().ToLowerInvariant();
        ParentId = parentId;
        Nodes = nodes?.ToArray() ?? Array.Empty<TreeNodeData>();
    }

    public static TreeData Full(IEnumerable<TreeNodeData>? nodes) => new(nodes, "full", null);
    public static TreeData Patch(string? parentId, IEnumerable<TreeNodeData>? nodes) => new(nodes, "patch", parentId);
    public static TreeData Empty() => Full(Array.Empty<TreeNodeData>());

    public string Serialize()
    {
        var payload = new
        {
            mode = Mode,
            parentId = ParentId,
            nodes = Nodes.Select(Convert).ToArray()
        };
        return ProtocolPrefix + JsonSerializer.Serialize(payload);
    }

    public override string ToString() => Serialize();

    /// <summary>是否为结构化树协议字符串（写回入口的判别单点）。</summary>
    public static bool IsProtocol(string? text)
        => text != null && text.StartsWith(ProtocolPrefix, StringComparison.Ordinal);

    /// <summary>剥离前缀得到 JSON（供值契约层解析；不在此依赖 IControlValue 之外类型）。</summary>
    public static string? GetJson(string? text)
        => IsProtocol(text) ? text![ProtocolPrefix.Length..] : null;

    private static object Convert(TreeNodeData n) => new
    {
        id = n.Id,
        text = n.Text,
        icon = n.Icon,
        lazy = n.Lazy,
        hasChildren = n.HasChildren,
        expanded = n.Expanded,
        children = n.Children?.Select(Convert).ToArray() ?? Array.Empty<object>()
    };

    /// <summary>树节点数据（与 TConfig.TreeNodeConfig 字段语义一致，独立定义以解耦程序集依赖）。</summary>
    public sealed class TreeNodeData
    {
        public string? Id { get; set; }
        public string? Text { get; set; }
        public string? Icon { get; set; }
        public bool Lazy { get; set; }
        public bool HasChildren { get; set; }
        public bool Expanded { get; set; }
        public List<TreeNodeData>? Children { get; set; }

        public TreeNodeData() { }

        public TreeNodeData(string id, string? text = null)
        {
            Id = id;
            Text = text ?? id;
        }

        public TreeNodeData AddChild(TreeNodeData child)
        {
            (Children ??= new List<TreeNodeData>()).Add(child);
            return this;
        }
    }
}

using System.Collections.Generic;
using System.Text.Json;
using System.Windows.Forms;
using TConfig;
using TConfig.Controls;

namespace WinFormsValueContract;

internal static partial class BuiltInValueContracts
{
    private static void RegisterTreeViewContract(IDictionary<string, ControlValueContract> target)
    {
        target["treeview"] = Contract(
            "treeview",
            ValueSemantic.Content,
            new Dictionary<ValueSemantic, ValueAccessor>
            {
                [ValueSemantic.Selection] = ValueAccessor.Create<TreeView>(ReadTreeViewSelection, WriteTreeViewSelection),
                [ValueSemantic.Content] = ValueAccessor.Create<TreeView>(ReadTreeViewContent, WriteTreeViewContent)
            },
            new Dictionary<ValueSemantic, string>
            {
                [ValueSemantic.Selection] = nameof(TreeView.AfterSelect)
            });
    }

    private static object? ReadTreeViewSelection(TreeView tv)
        => tv.SelectedNode?.Tag ?? tv.SelectedNode?.Text;

    private static string? WriteTreeViewSelection(TreeView tv, object? value)
    {
        if (value == null)
        {
            tv.SelectedNode = null;
            return null;
        }

        var node = FindTreeNode(tv.Nodes, value.ToString());
        if (node != null)
        {
            tv.SelectedNode = node;
            return node.Tag?.ToString() ?? node.Text;
        }
        return null;
    }

    private static TreeNode? FindTreeNode(TreeNodeCollection nodes, string? value)
    {
        foreach (TreeNode node in nodes)
        {
            if (node.Tag?.ToString() == value || node.Text == value) return node;
            var found = FindTreeNode(node.Nodes, value);
            if (found != null) return found;
        }
        return null;
    }

    /// <summary>Content 语义读：回读选中节点规范值（Tag ?? Text），与 Selection 读一致——保证 get/click 取到选中 id。</summary>
    private static object? ReadTreeViewContent(TreeView tv)
        => tv.SelectedNode?.Tag ?? tv.SelectedNode?.Text;

    /// <summary>
    /// Content 语义写（三路分派，零回归）：
    /// ① 结构化协议（TConfig.TreeProtocol 前缀）→ 任意深度重建 / 局部 patch；
    /// ② 多行文本 → 旧 folder/file 两层协议（<see cref="BuildTreeNodes"/>）；
    /// ③ 单行 → 匹配选中（兼容 set 选中）。默认语义即 Content，initCommand/刷新写入即可重建树。
    /// </summary>
    private static string? WriteTreeViewContent(TreeView tv, object? value)
    {
        var s = value?.ToString();
        if (string.IsNullOrEmpty(s))
        {
            tv.Nodes.Clear();
            tv.SelectedNode = null;
            return null;
        }

        if (TreeProtocol.IsProtocol(s))
        {
            WriteStructuredTree(tv, TreeProtocol.GetJson(s));
            return null;
        }

        if (s.IndexOf('\n') >= 0)
        {
            BuildTreeNodes(tv, s);
            return null;
        }

        return WriteTreeViewSelection(tv, s);
    }

    /// <summary>
    /// 结构化树写回：解析 TreeData 序列化的 JSON，按 mode 分派——
    /// <c>full</c> = 整树替换（保留展开态）；<c>patch</c> = 仅替换 parentId 节点的子节点（懒加载替换占位，不闪屏）。
    /// 解析失败静默跳过（不破坏现有树），与旧协议「空值不写」的宽容语义一致。
    /// </summary>
    private static void WriteStructuredTree(TreeView tv, string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return;

        TreeWire? wire;
        try
        {
            wire = JsonSerializer.Deserialize<TreeWire>(json, JsonOpts);
        }
        catch
        {
            return;
        }
        if (wire?.Nodes is null) return;

        if (string.Equals(wire.Mode, "patch", StringComparison.OrdinalIgnoreCase))
        {
            if (string.IsNullOrEmpty(wire.ParentId)) return;
            var parent = FindTreeNode(tv.Nodes, wire.ParentId);
            if (parent == null) return;
            PatchChildren(parent, wire.Nodes);
        }
        else
        {
            RebuildTree(tv, wire.Nodes);
        }
    }

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNameCaseInsensitive = true
    };

    /// <summary>整树替换：先记录展开态（按节点 id/Tag），重建后恢复，避免刷新导致的折叠。</summary>
    private static void RebuildTree(TreeView tv, List<TreeWireNode> nodes)
    {
        var expandedIds = new HashSet<string>(StringComparer.Ordinal);
        CollectExpanded(tv.Nodes, expandedIds);

        tv.BeginUpdate();
        try
        {
            tv.Nodes.Clear();
            tv.SelectedNode = null;
            foreach (var n in nodes)
                tv.Nodes.Add(BuildWireNode(n));
            RestoreExpanded(tv.Nodes, expandedIds);
        }
        finally
        {
            tv.EndUpdate();
        }
        tv.Refresh();
    }

    /// <summary>局部 patch：清掉目标节点旧子节点（含占位），换上真实子节点；空结果自动移除 + 号。</summary>
    private static void PatchChildren(TreeNode parent, List<TreeWireNode> nodes)
    {
        parent.TreeView?.BeginUpdate();
        try
        {
            parent.Nodes.Clear();
            foreach (var n in nodes)
                parent.Nodes.Add(BuildWireNode(n));
            // 加载完成：即使结果为空也清掉 + 号（Nodes 空 ⇒ 无 +）；并展开以呈现刚加载的子项。
            if (parent.Nodes.Count > 0) parent.Expand();
        }
        finally
        {
            parent.TreeView?.EndUpdate();
        }
    }

    private static TreeNode BuildWireNode(TreeWireNode wire)
    {
        var id = wire.Id ?? wire.Text ?? string.Empty;
        var node = new TreeNode(wire.Text ?? id) { Tag = id };
        if (wire.Children is { Count: > 0 })
        {
            foreach (var c in wire.Children)
                node.Nodes.Add(BuildWireNode(c));
        }
        else if (wire.Lazy || wire.HasChildren)
        {
            node.Nodes.Add(new TreeNode(TreeViewNodeMarkers.PlaceholderText)
            {
                Tag = TreeViewNodeMarkers.PlaceholderTag
            });
        }
        if (wire.Expanded) node.Expand();
        return node;
    }

    private static void CollectExpanded(TreeNodeCollection nodes, HashSet<string> ids)
    {
        foreach (TreeNode n in nodes)
        {
            if (n.IsExpanded && n.Tag is string tag
                && !string.Equals(tag, TreeViewNodeMarkers.PlaceholderTag, StringComparison.Ordinal))
                ids.Add(tag);
            if (n.Nodes.Count > 0) CollectExpanded(n.Nodes, ids);
        }
    }

    private static void RestoreExpanded(TreeNodeCollection nodes, HashSet<string> ids)
    {
        foreach (TreeNode n in nodes)
        {
            if (n.Tag is string tag && ids.Contains(tag) && n.Nodes.Count > 0)
                n.Expand();
            if (n.Nodes.Count > 0) RestoreExpanded(n.Nodes, ids);
        }
    }

    /// <summary>JSON 线协议 DTO（与 CommandFramework.Abstractions.TreeData 序列化字段一一对应）。</summary>
    private sealed class TreeWire
    {
        public string? Mode { get; set; }
        public string? ParentId { get; set; }
        public List<TreeWireNode>? Nodes { get; set; }
    }

    private sealed class TreeWireNode
    {
        public string? Id { get; set; }
        public string? Text { get; set; }
        public string? Icon { get; set; }
        public bool Lazy { get; set; }
        public bool HasChildren { get; set; }
        public bool Expanded { get; set; }
        public List<TreeWireNode>? Children { get; set; }
    }

    /// <summary>按目录树文本重建 TreeView 节点：文件夹行（无 /）为父节点，文件行（folder/file）为子节点（Text=文件，Tag=完整 id）。</summary>
    private static void BuildTreeNodes(TreeView tv, string treeText)
    {
        tv.BeginUpdate();
        try
        {
            tv.Nodes.Clear();
            tv.SelectedNode = null;
            var folderNodes = new Dictionary<string, TreeNode>(StringComparer.OrdinalIgnoreCase);
            foreach (var raw in treeText.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                var line = raw.Trim();
                if (line.Length == 0) continue;
                var slash = line.IndexOf('/');
                if (slash < 0)
                {
                    var folderNode = new TreeNode(line) { Tag = null };
                    tv.Nodes.Add(folderNode);
                    folderNodes[line] = folderNode;
                }
                else
                {
                    var folder = line.Substring(0, slash);
                    var file = line.Substring(slash + 1);
                    if (!folderNodes.TryGetValue(folder, out var folderNode))
                    {
                        folderNode = new TreeNode(folder) { Tag = null };
                        tv.Nodes.Add(folderNode);
                        folderNodes[folder] = folderNode;
                    }
                    folderNode.Nodes.Add(new TreeNode(file) { Tag = line });
                }
            }
        }
        finally
        {
            tv.EndUpdate();
        }

        // 建节点后强制重绘，避免“数据在、看不见”。
        tv.Refresh();
    }

    private static void RegisterDataGridViewContract(IDictionary<string, ControlValueContract> target)
    {
        target["datagridview"] = Contract(
            "datagridview",
            ValueSemantic.Selection,
            new Dictionary<ValueSemantic, ValueAccessor>
            {
                [ValueSemantic.Selection] = ValueAccessor.Create<DataGridView>(ReadDataGridViewSelection, WriteDataGridViewSelection)
            },
            new Dictionary<ValueSemantic, string>
            {
                [ValueSemantic.Selection] = nameof(DataGridView.SelectionChanged)
            });
    }

    private static object? ReadDataGridViewSelection(DataGridView dgv)
    {
        if (dgv.CurrentRow != null && !dgv.CurrentRow.IsNewRow)
            return dgv.CurrentRow.DataBoundItem?.ToString();
        return null;
    }

    private static string? WriteDataGridViewSelection(DataGridView dgv, object? value)
    {
        if (value == null)
        {
            dgv.ClearSelection();
            return null;
        }

        if (dgv.DataSource != null)
        {
            var str = value.ToString();
            foreach (DataGridViewRow row in dgv.Rows)
            {
                if (row.DataBoundItem?.ToString() == str)
                {
                    row.Selected = true;
                    dgv.CurrentCell = row.Cells[0];
                    return row.DataBoundItem?.ToString();
                }
            }
        }
        return null;
    }
}

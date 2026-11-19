#nullable enable

using System;
using System.Collections.Generic;
using System.Windows.Forms;
using TConfig;
using TConfig.ECS.Components;
using FrontEndDriven.Diagnostics;

namespace FrontEndDriven.ECS;

/// <summary>
/// 静态数据应用器：把 ControlStaticDataComponent（ControlFactory 从 ControlConfig 捕获的构造期静态数据）
/// 按控件类型应用物理控件。与 ControlStrategyRegistry（创建工厂）平行、与 ApplyControlBehavior（行为）互补——
/// 统一在 WinFormsOutputPort.CreateControl 创建期单点应用，不做快照差异重复应用（避免双写）。
/// 覆盖 schema 已声明但旧管线整体丢弃的静态属性（items/selectedIndex/checkedItems/columns/view/checked/dropDownStyle）。
/// </summary>
public static class ControlStaticDataApplier
{
    /// <summary>
    /// 控件类型 → 静态数据应用器（唯一真源）：<see cref="HasApplier"/> 的守卫集合与 <see cref="Apply"/> 的分派
    /// 由同一张表决定，不再维护「HashSet 白名单 + switch」两份（二者漂移会导致「声明覆盖却不应用」）。
    /// </summary>
    private static readonly Dictionary<string, Action<Control, ControlStaticDataComponent>> Appliers =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["combobox"] = (control, data) => ApplyComboBox(control as ComboBox, data),
            ["listbox"] = (control, data) => ApplyListBox(control as ListBox, data),
            ["checkedlistbox"] = (control, data) => ApplyCheckedListBox(control as CheckedListBox, data),
            ["domainupdown"] = (control, data) => ApplyDomainUpDown(control as DomainUpDown, data),
            ["listview"] = (control, data) => ApplyListView(control as ListView, data),
            ["checkbox"] = (control, data) => ApplyCheckBox(control as CheckBox, data),
            ["treeview"] = (control, data) => ApplyTreeView(control as TreeView, data)
        };

    public static bool HasApplier(string controlType)
        => !string.IsNullOrWhiteSpace(controlType) && Appliers.ContainsKey(controlType);

    public static void Apply(string controlType, Control control, ControlStaticDataComponent data)
    {
        if (!string.IsNullOrWhiteSpace(controlType) && Appliers.TryGetValue(controlType, out var apply))
            apply(control, data);
    }

    private static void ApplyComboBox(ComboBox? comboBox, ControlStaticDataComponent data)
    {
        if (comboBox == null) return;

        if (!string.IsNullOrWhiteSpace(data.DropDownStyle)
            && Enum.TryParse<ComboBoxStyle>(data.DropDownStyle, true, out var style))
        {
            comboBox.DropDownStyle = style;
        }

        if (data.Items is { Count: > 0 })
        {
            comboBox.Items.Clear();
            comboBox.Items.AddRange(data.Items.ToArray());
        }

        if (data.SelectedIndex is int idx && idx >= 0 && idx < comboBox.Items.Count)
            comboBox.SelectedIndex = idx;
    }

    private static void ApplyListBox(ListBox? listBox, ControlStaticDataComponent data)
    {
        if (listBox == null) return;

        if (data.Items is { Count: > 0 })
        {
            listBox.Items.Clear();
            listBox.Items.AddRange(data.Items.ToArray());
        }

        if (data.SelectedIndex is int idx && idx >= 0 && idx < listBox.Items.Count)
            listBox.SelectedIndex = idx;
    }

    private static void ApplyCheckedListBox(CheckedListBox? checkedListBox, ControlStaticDataComponent data)
    {
        if (checkedListBox == null) return;

        if (data.Items is { Count: > 0 })
        {
            checkedListBox.Items.Clear();
            checkedListBox.Items.AddRange(data.Items.ToArray());
        }

        if (data.CheckedItems is { Count: > 0 })
        {
            for (int i = 0; i < checkedListBox.Items.Count; i++)
            {
                if (data.CheckedItems.Contains(checkedListBox.Items[i]?.ToString()))
                    checkedListBox.SetItemChecked(i, true);
            }
        }
    }

    private static void ApplyDomainUpDown(DomainUpDown? domainUpDown, ControlStaticDataComponent data)
    {
        if (domainUpDown == null) return;

        if (data.Items is { Count: > 0 })
        {
            domainUpDown.Items.Clear();
            domainUpDown.Items.AddRange(data.Items.ToArray());
        }

        if (data.SelectedIndex is int idx && idx >= 0 && idx < domainUpDown.Items.Count)
            domainUpDown.SelectedIndex = idx;
    }

    private static void ApplyListView(ListView? listView, ControlStaticDataComponent data)
    {
        if (listView == null) return;

        if (!string.IsNullOrWhiteSpace(data.View)
            && Enum.TryParse<View>(data.View, true, out var view))
        {
            listView.View = view;
        }

        listView.FullRowSelect = data.FullRowSelect;
        listView.GridLines = data.GridLines;

        if (data.Columns is { Count: > 0 })
        {
            listView.Columns.Clear();
            foreach (var col in data.Columns)
            {
                listView.Columns.Add(new ColumnHeader
                {
                    Text = col.Text ?? col.Name,
                    Width = col.Width > 0 ? col.Width : 100
                });
            }
        }
    }

    private static void ApplyCheckBox(CheckBox? checkBox, ControlStaticDataComponent data)
    {
        if (checkBox == null) return;

        if (data.Checked is bool chk)
            checkBox.Checked = chk;
    }

    /// <summary>
    /// treeview 静态树应用：递归建任意深度节点（Tag=id，Text=text??id），lazy/hasChildren 且无显式子节点时
    /// 插入占位节点使 + 号出现；视觉开关（showLines/showPlusMinus/showRootLines）在此真正生效。
    /// </summary>
    private static void ApplyTreeView(TreeView? treeView, ControlStaticDataComponent data)
    {
        if (treeView == null) return;

        if (data.ShowLines.HasValue) treeView.ShowLines = data.ShowLines.Value;
        if (data.ShowPlusMinus.HasValue) treeView.ShowPlusMinus = data.ShowPlusMinus.Value;
        if (data.ShowRootLines.HasValue) treeView.ShowRootLines = data.ShowRootLines.Value;

        if (data.Nodes is not { Count: > 0 }) return;

        treeView.BeginUpdate();
        try
        {
            treeView.Nodes.Clear();
            foreach (var node in data.Nodes)
                treeView.Nodes.Add(BuildTreeNode(node));
        }
        finally
        {
            treeView.EndUpdate();
        }
    }

    /// <summary>由静态节点声明递归构造 TreeNode；Tag 承载 id（选中回读/懒加载 provider 的 key）。</summary>
    internal static TreeNode BuildTreeNode(TreeNodeConfig cfg)
    {
        var node = new TreeNode(cfg.Text ?? cfg.Id ?? string.Empty)
        {
            Tag = cfg.Id ?? (cfg.Text ?? string.Empty)
        };

        if (cfg.Children is { Count: > 0 })
        {
            foreach (var child in cfg.Children)
                node.Nodes.Add(BuildTreeNode(child));
        }
        else if (cfg.Lazy || cfg.HasChildren)
        {
            node.Nodes.Add(new TreeNode(TreeViewNodeMarkers.PlaceholderText)
            {
                Tag = TreeViewNodeMarkers.PlaceholderTag
            });
        }

        if (cfg.Expanded) node.Expand();
        return node;
    }
}

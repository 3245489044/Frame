using System.Runtime.CompilerServices;
using System.Windows.Forms;
using TConfig;

namespace WinFormsValueContract;

internal static partial class BuiltInValueContracts
{
    /// <summary>
    /// 该 ListView 的当前内容是否由表格协议写入（决定 Content 回读形态）。
    /// 按控件记录而非按列数推断：列数&gt;1 但用传统文本填充的存量页面，回读仍是换行文本（零回归）。
    /// </summary>
    private static readonly ConditionalWeakTable<ListView, object> TableWritten = new();

    private static readonly object TableWrittenMarker = new();

    /// <summary>
    /// 结构化表格写回（TableProtocol 分支，唯一实现）：
    /// 列数 &gt;1 ⇒ 按 cells 填 SubItems；列数 =1 ⇒ 每行只写 Text（与旧「多行文本」路径逐字等价）。
    /// 解析失败/空行集不破坏当前项（与树协议的宽容语义一致）。
    /// </summary>
    private static void WriteTableRows(ListView lv, IReadOnlyList<string[]> rows)
    {
        TableWritten.AddOrUpdate(lv, TableWrittenMarker);

        lv.BeginUpdate();
        try
        {
            lv.Items.Clear();
            lv.SelectedItems.Clear();

            var multiColumn = lv.Columns.Count > 1;
            foreach (var cells in rows)
            {
                var first = cells.Length > 0 ? cells[0] : string.Empty;
                var item = new ListViewItem(first);
                if (multiColumn)
                {
                    for (var i = 1; i < cells.Length; i++)
                    {
                        item.SubItems.Add(cells[i]);
                    }
                }

                lv.Items.Add(item);
            }
        }
        finally
        {
            lv.EndUpdate();
        }

        // 建项后强制重绘，避免「数据在、看不见」（与 BuildTreeNodes 同因同解）。
        lv.Refresh();
    }

    /// <summary>
    /// 多列内容回读（与 <see cref="WriteTableRows"/> 对称）：行 × cells，缺列补空串。
    /// 仅对「表格协议写过的控件」启用；传统文本填充的列表走旧路径（逐字不变）。
    /// </summary>
    private static string BuildTableProtocol(ListView lv)
    {
        var width = Math.Max(lv.Columns.Count, 1);
        foreach (ListViewItem item in lv.Items)
        {
            width = Math.Max(width, item.SubItems.Count);
        }

        var rows = new List<string[]>(lv.Items.Count);
        foreach (ListViewItem item in lv.Items)
        {
            var cells = new string[width];
            cells[0] = item.Text;
            for (var i = 1; i < width; i++)
            {
                cells[i] = i < item.SubItems.Count ? item.SubItems[i].Text : string.Empty;
            }

            rows.Add(cells);
        }

        return TableProtocol.Build(rows);
    }

    private static bool IsTableWritten(ListView lv) => TableWritten.TryGetValue(lv, out _);

    /// <summary>传统文本填充路径：清除表格标记，保证后续 Content 回读仍是换行文本。</summary>
    private static void ClearTableWritten(ListView lv) => TableWritten.Remove(lv);
}

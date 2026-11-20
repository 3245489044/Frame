using System.Text.Json;

namespace TConfig;

/// <summary>
/// 结构化表格写回协议（命令侧 TableData 序列化 ↔ 值契约侧解析的单一真源）。
/// 前缀用不可见字符，避免与用户普通文本冲突；值契约检测到前缀走结构化解析（按列填 SubItems），
/// 否则回落既有「多行文本 → 单列列表」路径（零回归）。
/// </summary>
public static class TableProtocol
{
    public const string Prefix = "\u0000TABLE1:";

    public static bool IsProtocol(string? text)
        => text != null && text.StartsWith(Prefix, StringComparison.Ordinal);

    public static string? GetJson(string? text)
        => IsProtocol(text) ? text![Prefix.Length..] : null;

    /// <summary>构造协议文本：rows = 行 × 单元格。</summary>
    public static string Build(IEnumerable<string[]> rows)
        => Prefix + JsonSerializer.Serialize(rows);

    /// <summary>
    /// 解析协议文本。返回 null = 非协议文本或坏件（调用方保持既有行为，不破坏当前项）。
    /// 空单元格统一为 string.Empty，不存在 null 元素。
    /// </summary>
    public static IReadOnlyList<string[]>? Parse(string? text)
    {
        var json = GetJson(text);
        if (json is null)
        {
            return null;
        }

        try
        {
            var rows = JsonSerializer.Deserialize<List<string?[]?>>(json);
            if (rows is null)
            {
                return null;
            }

            var result = new List<string[]>(rows.Count);
            foreach (var cells in rows)
            {
                result.Add(cells is null
                    ? Array.Empty<string>()
                    : Array.ConvertAll(cells, c => c ?? string.Empty));
            }

            return result;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

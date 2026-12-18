using System.Text;
using System.Text.Json.Nodes;

namespace Plate.JsonMethod.Utilities;

/// <summary>JSON Lines 文本构建唯一实现：每项序列化为单行并以换行结束。</summary>
public static class JsonlText
{
    public static string Join(IEnumerable<JsonNode?> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var builder = new StringBuilder();
        foreach (var row in rows)
        {
            if (row is null) continue;
            builder.Append(row.ToJsonString()).Append('\n');
        }
        return builder.ToString();
    }
}

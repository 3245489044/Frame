using System.Text.Json.Nodes;

namespace Modules.Frameworks.BaseContextKernel;

/// <summary>JSON 节点的文本投影辅助：节点读取异常返回 null，字符串列表保留非空白项。</summary>
public static class JsonTextAccess
{
    public static string? Text(JsonNode? node)
    {
        if (node is null) return null;
        try
        {
            if (node is JsonValue value && value.TryGetValue<string>(out var text)) return text;
            return node.ToString();
        }
        catch
        {
            return null;
        }
    }

    public static List<string> StringList(JsonNode? node)
    {
        var result = new List<string>();
        if (node is not JsonArray array) return result;
        foreach (var item in array)
        {
            var text = item?.ToString();
            if (!string.IsNullOrWhiteSpace(text)) result.Add(text!);
        }
        return result;
    }
}

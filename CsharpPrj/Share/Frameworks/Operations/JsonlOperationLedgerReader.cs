using System.Text.Json;

namespace Share.Frameworks.Operations;

/// <summary>账本序号缺口（同一 operationId 的 seq 不连续）。</summary>
public sealed record OperationLedgerGap(string OperationId, long Expected, long Actual);

/// <summary>
/// JSONL 账本只读解析器（B0.6）：把「事件断流」变成可复算的结构事实。
/// <para>只读：不写账、不改账；缺口由调用方决定可见化/判红（门禁 G-OP-0 与测试共用同一实现）。</para>
/// </summary>
public static class OperationLedgerReader
{
    /// <summary>列出序号缺口（首个 seq 不为 1、跳号、重复/回退均记一条）。</summary>
    public static IReadOnlyList<OperationLedgerGap> FindSequenceGaps(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            return Array.Empty<OperationLedgerGap>();

        var next = new Dictionary<string, long>(StringComparer.Ordinal);
        var gaps = new List<OperationLedgerGap>();

        foreach (var line in File.ReadLines(filePath))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;

            JsonDocument document;
            try
            {
                document = JsonDocument.Parse(line);
            }
            catch (JsonException)
            {
                continue; // 半行/损坏行不参与序号判据（由原始输出保留另行取证）。
            }

            using (document)
            {
                var root = document.RootElement;
                if (!root.TryGetProperty("operationId", out var idElement)
                    || !root.TryGetProperty("seq", out var seqElement))
                {
                    continue;
                }

                var operationId = idElement.GetString();
                if (string.IsNullOrWhiteSpace(operationId) || !seqElement.TryGetInt64(out var seq))
                    continue;

                var expected = next.TryGetValue(operationId, out var current) ? current : 1;
                if (seq != expected)
                    gaps.Add(new OperationLedgerGap(operationId, expected, seq));

                next[operationId] = seq + 1;
            }
        }

        return gaps;
    }
}

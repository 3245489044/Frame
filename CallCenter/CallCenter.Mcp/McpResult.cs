namespace CallCenter.Mcp;

/// <summary>
/// MCP 调用结果文本 → 上层值的宽容封包（TH-9 单一实现，C1 回归锚点）。
/// 统一客户端已把 MCP content 提取为文本；本类决定该文本如何呈给上层：
/// 可解析 JSON → 结构化值（<see cref="System.Text.Json.JsonElement"/>）；否则 → 原文 string。
/// <para>
/// 判据单源（DUP-13）：解析只经 <see cref="McpProtocol.TryParseElement"/>，本类不持有第二套解析规则
/// （否则同一 TH-9 语义两种产出形态 ⇒ 字节比对失效）。
/// </para>
/// </summary>
public static class McpResult
{
    /// <summary>按 TH-9 宽容处理：可解析 JSON → 结构化元素；解析失败（非 JSON 文本）→ 原样字符串。</summary>
    public static object? CoerceStructured(string text)
        => McpProtocol.TryParseElement(text) is { } element ? element : text;
}

using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using ModelContextProtocol.Protocol;

namespace CallCenter.Mcp;

/// <summary>
/// MCP 传输线缆的通用协议原语（SingleImplementation / TH-12）——统一承载 "MCP 端点 ↔ 上层值" 的往返变换，
/// 供 <see cref="McpClientConnection"/>（stdio）与 <see cref="CallCenterHttpMcpClient"/>（Streamable HTTP）等所有
/// client 共用，不再各 client 自写第二份入参解析 / content 提取（对齐 FormatFidelity / Collect 确定性提取语义）。
/// 与具体端点 / 传输方式无关，是纯静态可单测函数。
/// </summary>
public static class McpProtocol
{
    /// <summary>把 JSON 对象入参解析为 SDK 可空值字典；空 / 非法入参 → null（无实参调用）。</summary>
    public static IReadOnlyDictionary<string, object?>? ParseArguments(string? argumentsJson)
    {
        if (string.IsNullOrWhiteSpace(argumentsJson))
            return null;

        var obj = JsonSerializer.Deserialize<Dictionary<string, object?>>(argumentsJson);
        if (obj is null)
            return null;

        var map = new Dictionary<string, object?>(obj.Count, StringComparer.OrdinalIgnoreCase);
        foreach (var kv in obj)
            map[kv.Key] = kv.Value;
        return map;
    }

    /// <summary>
    /// 把 MCP CallTool 响应的 content（多为 text 片段数组）拼接为文本；无可提取片段时回退整段序列化 JSON。
    /// 这是从统一 JSON 线缆到结果的确定性提取，不绑定具体 content 子类型。
    /// </summary>
    public static string ExtractText(object content)
    {
        string json;
        try
        {
            json = JsonSerializer.Serialize(content);
        }
        catch
        {
            return string.Empty;
        }

        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Array)
            return json;

        var parts = new List<string>();
        foreach (var item in doc.RootElement.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.Object &&
                item.TryGetProperty("text", out var text) &&
                text.ValueKind == JsonValueKind.String)
            {
                var s = text.GetString();
                if (!string.IsNullOrWhiteSpace(s))
                    parts.Add(s);
            }
        }

        return parts.Count > 0 ? string.Join(Environment.NewLine, parts) : json;
    }

    /// <summary>
    /// 结构化结果提取单源（INV-5）：<c>StructuredContent</c> 优先 → <c>text</c> 可解析 JSON → 原样文本。
    /// <para>返回 <c>FellBackToText=true</c> 表示结构化面缺失且文本不可解析（调用方须可见化 <c>structured_fallback</c>，禁静默）。</para>
    /// </summary>
    /// <param name="text">文本视图（可空）。</param>
    /// <param name="structured">结构化内容（SDK <c>CallToolResult.StructuredContent</c>）。</param>
    public static (string Text, string? StructuredJson, bool FellBackToText) ExtractStructured(
        string? text, JsonElement? structured)
    {
        if (structured is { } value
            && value.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null))
        {
            var raw = value.GetRawText();
            McpProtocolTrace.StructuredResult();
            return (string.IsNullOrWhiteSpace(text) ? raw : text!, raw, false);
        }

        var json = TryParseJson(text);
        return (text ?? string.Empty, json, json is null);
    }

    /// <summary>文本可解析为 JSON ⇒ 返回紧凑 JSON；否则 null（不抛）。</summary>
    public static string? TryParseJson(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;

        try
        {
            using var doc = JsonDocument.Parse(text!);
            return doc.RootElement.GetRawText();
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>宿主注入约束的 <c>_meta</c> 键名（单源：client 写 / server 读共用）。</summary>
    public static class MetaKeys
    {
        /// <summary>调用键。</summary>
        public const string CallId = "wf.call_id";

        /// <summary>所属 run。</summary>
        public const string RunId = "wf.run_id";

        /// <summary>所属轮。</summary>
        public const string Round = "wf.round";

        /// <summary>任务键。</summary>
        public const string TaskKey = "wf.task_key";

        /// <summary>历史容器键。</summary>
        public const string HistoryId = "wf.history_id";

        /// <summary>工作流端点命名空间。</summary>
        public const string WorkflowId = "wf.workflow_id";

        /// <summary>绝对截止（ISO-8601 往返格式）。</summary>
        public const string DeadlineUtc = "wf.deadline_utc";
    }

    /// <summary>把宿主键值投影为请求 <c>_meta</c> 对象；全空 ⇒ null（禁写空对象冒充注入）。</summary>
    public static JsonObject? ToMetaObject(IReadOnlyDictionary<string, string?>? meta)
    {
        if (meta is null || meta.Count == 0)
            return null;

        var obj = new JsonObject();
        foreach (var kv in meta)
        {
            if (string.IsNullOrWhiteSpace(kv.Key) || kv.Value is null)
                continue;
            obj[kv.Key] = JsonValue.Create(kv.Value);
        }

        return obj.Count > 0 ? obj : null;
    }

    /// <summary>
    /// 从请求信封读宿主注入约束（<c>_meta</c>）。缺失/不可解析 ⇒ <see cref="McpCallMeta.Empty"/>
    /// （= 继承语义，禁以缺省常量冒充宿主注入）。
    /// </summary>
    /// <param name="request">SDK 原始 JSON-RPC 请求（可空）。</param>
    public static McpCallMeta ReadCallMeta(JsonRpcRequest? request)
    {
        var meta = TryReadMetaObject(request);
        if (meta is null)
            return McpCallMeta.Empty;

        return new McpCallMeta(
            CallId: ReadString(meta, MetaKeys.CallId),
            RunId: ReadString(meta, MetaKeys.RunId),
            Round: ReadInt(meta, MetaKeys.Round),
            TaskKey: ReadString(meta, MetaKeys.TaskKey),
            HistoryId: ReadString(meta, MetaKeys.HistoryId),
            WorkflowId: ReadString(meta, MetaKeys.WorkflowId),
            DeadlineUtc: ReadDeadline(meta, MetaKeys.DeadlineUtc));
    }

    private static JsonObject? TryReadMetaObject(JsonRpcRequest? request)
    {
        if (request?.Params is null)
            return null;

        try
        {
            if (request.Params is JsonObject direct && direct["_meta"] is JsonObject directMeta)
                return directMeta;

            if (JsonSerializer.SerializeToNode(request.Params) is JsonObject node
                && node["_meta"] is JsonObject meta)
            {
                return meta;
            }
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or InvalidOperationException)
        {
            // 信封不可读 ⇒ 视为未注入（继承语义）；调用方据 null 走缺省路径，不静默改写。
        }

        return null;
    }

    private static string? ReadString(JsonObject meta, string key)
        => meta.TryGetPropertyValue(key, out var node)
            && node is JsonValue value
            && value.TryGetValue<string>(out var text)
            && !string.IsNullOrWhiteSpace(text)
                ? text
                : null;

    private static int ReadInt(JsonObject meta, string key)
    {
        if (!meta.TryGetPropertyValue(key, out var node) || node is not JsonValue value)
            return 0;
        if (value.TryGetValue<int>(out var parsed))
            return parsed;
        return value.TryGetValue<string>(out var text)
            && int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var fromText)
                ? fromText
                : 0;
    }

    private static DateTimeOffset? ReadDeadline(JsonObject meta, string key)
        => ReadString(meta, key) is { } text
            && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var at)
                ? at
                : null;
}

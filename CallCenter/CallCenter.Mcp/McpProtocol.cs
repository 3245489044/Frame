using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using ModelContextProtocol;
using ModelContextProtocol.Client;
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
    /// <summary>MCPBridge（Node stdio）可执行文件缺省名（单源：所有 client 共用，禁各自声明）。</summary>
    public const string DefaultNodePath = "node";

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

    /// <summary>
    /// 文本可解析为 JSON ⇒ 返回**独立**的 <see cref="JsonElement"/>（可脱离源文档存活）；否则 null（不抛）。
    /// <para>单源：凡是「文本→结构化」的一律经此（<see cref="McpResult"/> 转调），禁各处自写解析分支。</para>
    /// </summary>
    /// <param name="text">待解析文本（可空）。</param>
    public static JsonElement? TryParseElement(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;

        try
        {
            using var doc = JsonDocument.Parse(text!);
            return doc.RootElement.Clone();
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// tools/list 结果 → <see cref="McpToolInfo"/> 投影**单源**（DUP-11/ERR-15）：
    /// 保留 <see cref="Tool.InputSchema"/>；缺失一律 <c>null</c>（不伪造空对象冒充 schema）。
    /// </summary>
    /// <param name="tools">协议侧工具定义（<c>McpClientTool.ProtocolTool</c>）。</param>
    public static IReadOnlyList<McpToolInfo> ToToolInfos(IEnumerable<Tool> tools)
    {
        ArgumentNullException.ThrowIfNull(tools);

        var list = new List<McpToolInfo>();
        foreach (var tool in tools)
        {
            var schema = tool.InputSchema.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null
                ? (JsonElement?)null
                : tool.InputSchema;
            list.Add(new McpToolInfo(tool.Name, tool.Description, schema));
        }

        return list;
    }

    /// <summary>
    /// 单次工具调用的**唯一执行体**（DUP-01 收敛）：截止合流 → 参数解析 → 进度桥 → SDK 调用 → 文本/结构化提取。
    /// <para>各 client 只注入 SDK 调用委托（HTTP / stdio 的连接前置各异），不再各自复制调用主体。</para>
    /// </summary>
    /// <param name="toolName">工具名。</param>
    /// <param name="argumentsJson">入参 JSON（原样透传）。</param>
    /// <param name="context">宿主约束（进度 / 截止 / <c>_meta</c>）；null = 未接线。</param>
    /// <param name="invoke">SDK 调用委托（参数：入参字典 / 进度 / 请求选项 / 令牌）。</param>
    /// <param name="ct">调用方令牌。</param>
    public static async Task<McpCallResponse> ExecuteCallAsync(
        string toolName,
        string? argumentsJson,
        McpCallContext? context,
        Func<IReadOnlyDictionary<string, object?>?, IProgress<ProgressNotificationValue>?, RequestOptions?, CancellationToken, ValueTask<CallToolResult>> invoke,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(invoke);

        // 截止单源：只消费宿主给定 deadline（不自造常量）；无截止则仅随调用方令牌。
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        if (context?.DeadlineUtc is { } deadline)
        {
            var remaining = deadline - DateTimeOffset.UtcNow;
            if (remaining <= TimeSpan.Zero)
                throw new McpDeadlineExceededException(toolName, cts.Token);
            cts.CancelAfter(remaining);
        }

        var args = ParseArguments(argumentsJson);
        var meta = ToMetaObject(context?.Meta);
        var options = meta is null ? null : new RequestOptions { Meta = meta };

        CallToolResult response;
        try
        {
            response = await invoke(args, ToSdkProgress(context?.Progress), options, cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested && cts.IsCancellationRequested)
        {
            // 宿主截止到点（非调用方主动取消）：可见化后以**可分类类型**抛出，禁降级为普通失败，也禁冒充调用方取消。
            McpProtocolTrace.CancelDelivered();
            throw new McpDeadlineExceededException(toolName, cts.Token);
        }

        var text = ExtractText(response.Content);
        var (view, structured, fellBack) = ExtractStructured(text, response.StructuredContent);
        if (fellBack && !string.IsNullOrWhiteSpace(view))
            McpProtocolTrace.StructuredFallback(toolName);

        return response.IsError == true
            ? McpCallResponse.Fail(string.IsNullOrWhiteSpace(view) ? $"调用 '{toolName}' 失败（MCP isError）" : view, structured)
            : McpCallResponse.Ok(string.IsNullOrWhiteSpace(view) ? "null" : view, structured);
    }

    /// <summary>平台进度出口 → SDK 进度通知（值为证据，不参与业务判定）；每帧计入 <c>McpProgressForwarded</c>。</summary>
    /// <param name="progress">平台进度出口（可空）。</param>
    public static IProgress<ProgressNotificationValue>? ToSdkProgress(IProgress<McpProgress>? progress)
        => progress is null
            ? null
            // 同步中转（ToolProgressRelay）：禁 Progress<T> 的异步投递（阶段序不可复算，DUP-03/ERR-18）。
            : new CallCenter.Core.Tools.ToolProgressRelay<ProgressNotificationValue>(p =>
            {
                McpProtocolTrace.ProgressForwarded();
                progress.Report(new McpProgress(
                    Stage: p.Message ?? "progress",
                    Percent: p.Total is { } total and > 0 ? (int)(p.Progress / total * 100) : null,
                    Detail: p.Message));
            });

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

    private static int? ReadInt(JsonObject meta, string key)
    {
        if (!meta.TryGetPropertyValue(key, out var node) || node is not JsonValue value)
            return null;
        if (value.TryGetValue<int>(out var parsed))
            return parsed;
        return value.TryGetValue<string>(out var text)
            && int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var fromText)
                ? fromText
                : null;
    }

    private static DateTimeOffset? ReadDeadline(JsonObject meta, string key)
        => ReadString(meta, key) is { } text
            && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var at)
                ? at
                : null;
}

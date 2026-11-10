using System.Text.Json.Serialization;

namespace CallCenter.Mcp;

/// <summary>
/// 协议失败载荷（Frame 侧单形态）—— MCP 工具面错误的**唯一**结构载体（取代匿名对象 <c>status=error</c> 拼装）。
/// <para>
/// 域分离（SEP）：本类型只表达「协议层失败」；业务失败信封属 Agent 侧 <c>AgentErrorEnvelope</c>，
/// 二者字段集各自单源，禁跨层借用（否则同名「错误结果」两种字段集 ⇒ 不可判等）。
/// </para>
/// </summary>
public sealed record McpFailurePayload
{
    /// <summary>固定 <c>error</c>。</summary>
    [JsonPropertyName("status")]
    public string Status { get; init; } = "error";

    /// <summary>失败类别（<see cref="McpFailureKinds"/> 受控词）。</summary>
    [JsonPropertyName("kind")]
    public string Kind { get; init; } = McpFailureKinds.ProtocolError;

    /// <summary>工具名（可空 = 与具体工具无关）。</summary>
    [JsonPropertyName("tool")]
    public string? Tool { get; init; }

    /// <summary>有界诊断文本。</summary>
    [JsonPropertyName("message")]
    public string Message { get; init; } = string.Empty;

    /// <summary>构造（工具面缺失 / 未装配）。</summary>
    /// <param name="kind">失败类别。</param>
    /// <param name="message">诊断文本。</param>
    /// <param name="tool">工具名（可空）。</param>
    public static McpFailurePayload Of(string kind, string message, string? tool = null)
        => new() { Kind = kind, Message = message ?? string.Empty, Tool = tool };
}

/// <summary>协议失败类别（受控词表；新增值须同时给出生产点）。</summary>
public static class McpFailureKinds
{
    /// <summary>工具面未注入（承载未装配）。</summary>
    public const string Unassembled = "unassembled";

    /// <summary>工具名不在承载工具面内。</summary>
    public const string UnknownTool = "unknown-tool";

    /// <summary>其它协议错误（执行失败等）。</summary>
    public const string ProtocolError = "protocol-error";
}

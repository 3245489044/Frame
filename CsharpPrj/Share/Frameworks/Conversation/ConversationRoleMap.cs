namespace Share.Conversation;

/// <summary>
/// 会话消息 kind 受控词（节点侧词表；wire 词是另一层，禁混用）。
/// </summary>
public static class ConversationKinds
{
    /// <summary>用户消息帧。</summary>
    public const string UserMessage = "user-message";

    /// <summary>助手终答帧。</summary>
    public const string AssistantMessage = "assistant-message";

    /// <summary>失败/诊断帧。</summary>
    public const string Fault = "fault";
}

/// <summary>wire 出口方言（同一角色表按方言渲染，禁各 wire 自持角色 switch）。</summary>
public enum ConversationWireDialect
{
    /// <summary>OpenAI chat（role ∈ system/user/assistant/tool）。</summary>
    OpenAi,

    /// <summary>Claude Messages（role ∈ user/assistant）。</summary>
    Claude,

    /// <summary>Cline 上下文（role ∈ user/assistant，tool 折叠进 assistant）。</summary>
    ClineContext,

    /// <summary>Cline 消息编解码（type ∈ user/assistant/tool_result/error/info）。</summary>
    ClineCodec,
}

/// <summary>
/// 会话角色映射**唯一实现**（原四处各写一份：Canon 重建 / 归档投影 / OpenAI wire / Cline codec）。
/// <para>
/// 两个输入词表（节点 kind、归档 role 词）与一个输出词表（wire token）全部收敛在本模块；
/// 未知词一律落同一个显式值 <see cref="ConversationRole.Unknown"/>（禁 Tool/丢弃/system/info 四种兜底）。
/// </para>
/// <para>
/// 例外口径：<see cref="FromKind"/> 的兜底是 Tool —— 节点 kind 词表把「未登记 kind」定义为过程帧，
/// 这是**分类**而非「角色未知」；角色未知只在 <see cref="FromRawRole"/> 发生。
/// </para>
/// </summary>
public static class ConversationRoleMap
{
    /// <summary>节点 kind → 角色（Canon 重建与帧投影共用；唯一 kind 表）。</summary>
    public static ConversationRole FromKind(string? kind)
        => kind?.Trim().ToLowerInvariant() switch
        {
            ConversationKinds.UserMessage => ConversationRole.User,
            ConversationKinds.AssistantMessage => ConversationRole.Assistant,
            ConversationKinds.Fault => ConversationRole.Error,
            // 节点侧过程帧（工具调用/输出/命令/思考/询问/通知…）统一折叠为 Tool 气泡。
            _ => ConversationRole.Tool,
        };

    /// <summary>归档 / wire 原始 role 词 → 角色（唯一 role 词表；未知 ⇒ <see cref="ConversationRole.Unknown"/>）。</summary>
    public static ConversationRole FromRawRole(string? raw)
        => raw?.Trim().ToLowerInvariant() switch
        {
            "user" or "human" or "user_feedback" or ConversationKinds.UserMessage => ConversationRole.User,
            "assistant" or "ai" or "bot" or "model" or ConversationKinds.AssistantMessage or "say" => ConversationRole.Assistant,
            "tool" or "tool_result" or "tool-result" or "command_output" or "use_tool"
                or "reasoning" or "ask" or "command" => ConversationRole.Tool,
            "system" => ConversationRole.System,
            "fault" or "error" => ConversationRole.Error,
            _ => ConversationRole.Unknown,
        };

    /// <summary>角色是否允许下发到 wire：<see cref="ConversationRole.Unknown"/> **不可下发**（本地拒发，禁带病出网）。</summary>
    public static bool IsSendable(ConversationRole role) => role is not ConversationRole.Unknown;

    /// <summary>角色 → wire token（唯一输出表；各方言仅词面差异，决策点唯一）。
    /// <para>Unknown 不可下发：返回 <c>false</c>（**不抛**——消息路径上的异常会把「单条拒发」放大成「整轮崩溃」）。
    /// 调用方须据此跳过该条并留拒绝日志。</para></summary>
    public static bool TryToWire(ConversationRole role, ConversationWireDialect dialect, out string token)
    {
        if (!IsSendable(role))
        {
            token = string.Empty;
            return false;
        }

        token = ToWireCore(role, dialect);
        return true;
    }

    private static string ToWireCore(ConversationRole role, ConversationWireDialect dialect) => dialect switch
    {
        ConversationWireDialect.OpenAi => role switch
        {
            ConversationRole.User => "user",
            ConversationRole.Assistant => "assistant",
            ConversationRole.Tool => "tool",
            ConversationRole.System => "system",
            // OpenAI 无 error role：错误消息仍以 assistant 承载（可逆性由 archive 侧 Payload 保留）。
            ConversationRole.Error => "assistant",
            // 不可达：Unknown 已被 TryToWire 拦截；保底返回协议安全值而**不抛**（消息路径禁抛）。
            _ => "assistant",
        },
        ConversationWireDialect.Claude => role switch
        {
            ConversationRole.User => "user",
            ConversationRole.System => "user", // system 由 wire 头部的 system 段承载，正文轮次不单列
            _ => "assistant",
        },
        ConversationWireDialect.ClineContext => role switch
        {
            ConversationRole.User => "user",
            _ => "assistant",
        },
        ConversationWireDialect.ClineCodec => role switch
        {
            ConversationRole.User => "user",
            ConversationRole.Assistant => "assistant",
            ConversationRole.Tool => "tool_result",
            ConversationRole.Error => "error",
            ConversationRole.System => "info",
            // 不可达：Unknown 已被 TryToWire 拦截；保底协议安全值，不抛。
            _ => "info",
        },
        _ => "assistant",
    };
}

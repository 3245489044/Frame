namespace Share.Conversation;

/// <summary>
/// 呈现通道词（<see cref="MessageChannel"/> → 声明面词面）—— **唯一实现**：
/// 呈现身份裁决（<c>PresentationResolver</c>）与机制侧渲染项（<c>ConversationRenderItem</c>）共用。
/// <para>null = 未声明（旧数据/未知）：<c>dialogue</c> 只是词面缺省，<b>不</b>表示把未知提升为气泡。</para>
/// </summary>
public static class ConversationChannelWords
{
    /// <summary>对话气泡通道词。</summary>
    public const string Dialogue = "dialogue";

    /// <summary>操作流通道词。</summary>
    public const string Operation = "operation";

    /// <summary>过程流通道词。</summary>
    public const string Process = "process";

    /// <summary>通道 → 词（null ⇒ <see cref="Dialogue"/>）。</summary>
    /// <param name="channel">呈现通道（可空）。</param>
    public static string Of(MessageChannel? channel) => channel switch
    {
        MessageChannel.Operation => Operation,
        MessageChannel.Process => Process,
        _ => Dialogue,
    };
}
